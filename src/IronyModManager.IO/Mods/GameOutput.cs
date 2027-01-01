using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Mods;
using IronyModManager.IO.Common.Readers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace IronyModManager.IO.Mods;

public partial class ModWriter
{
    private const string StagePrefix = ".irony-order-";

    // Every file that Apply itself can put into its private folder, for all launcher formats.
    private static readonly string[] StageFiles =
    [
        Constants.Mod_registry_path, Constants.Game_data_path, Constants.DLC_load_path, Constants.Content_load_path, Constants.Playsets_path,
        .. new[] { Constants.Sql_db_path, Constants.Sql_db_beta_path }.SelectMany(file => new[] { file, file + "-wal", file + "-shm", file + "-journal" })
    ];

    // Run the existing writers against private copies. Publish each file atomically,
    // counting verified moves so the caller can distinguish partial installation.
    public void PublishOrder(ModWriterParameters order, Action beforePublish, Action<bool> completed,
        Action<string> phase, CancellationToken token)
    {
        string[] names = order.DescriptorType switch
        {
            DescriptorType.DescriptorMod => [Constants.Mod_registry_path, Constants.Game_data_path,
                Constants.Sql_db_path, Constants.Sql_db_beta_path, Constants.DLC_load_path],
            DescriptorType.JsonMetadata => [Constants.Sql_db_path, Constants.Sql_db_beta_path, Constants.Content_load_path],
            DescriptorType.JsonMetadataV2 => [Constants.Playsets_path],
            _ => throw new InvalidDataException()
        };
        var guard = new PatchCompatibility();
        var retry = new FileRetry(token);
        // Another program can hold a file for a moment. As in v1, only the database is not tried again.
        T Patient<T>(string file, Func<T> action)
        {
            if (!file.EndsWith(".sqlite", StringComparison.Ordinal)) return retry.Run(action);
            try { return action(); }
            catch (Exception ex) when (ex.IsFileFailure() && (!ex.IsWriteRefused() || InUse(file))) { throw new LauncherDatabaseException(ex); }
        }
        // Windows refuses to replace a file in use with the same error as a missing permission.
        bool InUse(string file)
        {
            try { using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.IsFileFailure() && !ex.IsWriteRefused() && File.Exists(file); }
            return false;
        }
        var root = order.RootDirectory;
        guard.VerifyDescriptorSource(root);
        var identity = PatchCompatibility.RootId(root);
        RemoveOldStages(root, identity);
        var stage = Path.Combine(root, StagePrefix + Guid.NewGuid().ToString("N"));
        DescriptorPin.RequireAbsent(stage);
        Directory.CreateDirectory(stage);
        var stageId = PatchCompatibility.DirectoryId(stage);
        var inputs = new Dictionary<string, string>();
        var output = new Dictionary<string, string>();
        void Verify()
        {
            if (identity != PatchCompatibility.RootId(root) || stageId != PatchCompatibility.DirectoryId(stage))
                throw new IOException();
        }
        string Observe(string file, string copy = null)
        {
            Verify();
            if (file.EndsWith(".sqlite", StringComparison.Ordinal))
                foreach (var suffix in new[] { "-wal", "-shm", "-journal" }) DescriptorPin.RequireAbsent(file + suffix);
            try
            {
                if ((File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReadOnly)) != 0 || PatchCompatibility.IsLink(new System.IO.FileInfo(file)))
                    throw new IOException();
            }
            catch (FileNotFoundException) { return null; }
            using var input = Patient(file, () => guard.OpenReportInput(file));
            if (input.Length > (file.EndsWith(".json", StringComparison.Ordinal) ? 64L << 20 : 2L << 30))
                throw new InvalidDataException();
            using var target = copy == null ? null : new FileStream(copy, FileMode.CreateNew, FileAccess.Write);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[131072];
            int n;
            while ((n = input.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, n);
                target?.Write(buffer, 0, n);
            }
            Patient(file, () => { guard.CheckReportInput(input, file); return true; });
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        try
        {
            foreach (var name in names)
            {
                token.ThrowIfCancellationRequested();
                inputs[name] = Observe(Path.Combine(root, name), Path.Combine(stage, name));
            }
            phase("serialize");
            order.RootDirectory = stage;
            if (!ApplyModsAsync(order).GetAwaiter().GetResult()) throw new IOException();
            phase("validate");
            foreach (var name in names)
            {
                var file = Path.Combine(stage, name);
                if (Observe(Path.Combine(root, name)) != inputs[name]) throw new IOException();
                if (name.EndsWith(".json", StringComparison.Ordinal) && inputs[name] != null)
                    PreserveFields(Path.Combine(root, name), file, name, retry);
                output[name] = Observe(file) ?? throw new IOException();
            }
            token.ThrowIfCancellationRequested();
            beforePublish();
            phase("install");
            foreach (var name in names)
            {
                var file = Path.Combine(root, name);
                var next = Path.Combine(stage, name);
                if (Observe(file) != inputs[name] || Observe(next) != output[name]) throw new IOException();
                var changed = inputs[name] != output[name];
                if (changed) Patient(file, () => { File.Move(next, file, inputs[name] != null); return true; });
                // Counted before the check, because the file is already changed.
                completed(changed);
                if (Observe(file) != output[name]) throw new IOException();
            }
        }
        finally
        {
            order.RootDirectory = root;
            RemoveStage(stage, Verify);
        }
    }

    // The cleanup never decides about the result of Apply, so its errors only go to the log.
    private void RemoveStage(string stage, Action verify)
    {
        try
        {
            var left = false;
            foreach (var name in StageFiles)
            {
                verify();
                try { File.Delete(Path.Combine(stage, name)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    left = true;
                    logger.Error(ex);
                }
            }
            verify();
            if (!left) Directory.Delete(stage);
        }
        catch (Exception ex) { logger.Error(ex); }
    }

    // A folder whose cleanup failed stays until the next Apply. The caller holds the lock of this game,
    // so no other Irony works in it. A folder with anything that Irony did not put there is never touched.
    private void RemoveOldStages(string root, string identity)
    {
        try
        {
            foreach (var old in new DirectoryInfo(root).GetDirectories(StagePrefix + "*")) RemoveOld(old);
        }
        catch (Exception ex) { logger.Error(ex); }

        void RemoveOld(DirectoryInfo old)
        {
            try
            {
                var id = old.Name[StagePrefix.Length..];
                if (!old.Name.StartsWith(StagePrefix, StringComparison.Ordinal) || !Guid.TryParseExact(id, "N", out var guid) ||
                    guid.ToString("N") != id || PatchCompatibility.IsLink(old) ||
                    old.EnumerateFileSystemInfos().Any(e => e is not System.IO.FileInfo || PatchCompatibility.IsLink(e) ||
                        !StageFiles.Contains(e.Name, StringComparer.Ordinal))) return;
                var folder = PatchCompatibility.DirectoryId(old.FullName);
                RemoveStage(old.FullName, () =>
                {
                    if (identity != PatchCompatibility.RootId(root) || folder != PatchCompatibility.DirectoryId(old.FullName))
                        throw new IOException();
                });
            }
            catch (Exception ex) { logger.Error(ex); }
        }
    }

    private void PreserveFields(string source, string destination, string name, FileRetry retry)
    {
        JObject Read(string path)
        {
            using var file = retry.Run(() => new PatchCompatibility().OpenReportInput(path));
            using var input = new StreamReader(file);
            using var json = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None };
            return JObject.Load(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        }
        var original = Read(source);
        var result = Read(destination);
        void Carry(JObject old, JObject next)
        {
            foreach (var field in old.Properties())
            {
                var current = next.GetValue(field.Name, StringComparison.OrdinalIgnoreCase);
                if (current == null) next.Add(field.Name, field.Value);
                else if (current is JObject a && field.Value is JObject b) Carry(b, a);
                else if (current is JArray items && field.Value is JArray prior &&
                    field.Name.Equals("playsets", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var item in items.OfType<JObject>())
                    {
                        var match = prior.OfType<JObject>().SingleOrDefault(x => (string)x["name"] == (string)item["name"]);
                        if (match != null) Carry(match, item);
                    }
                }
            }
        }
        if (name == Constants.Mod_registry_path)
        {
            foreach (var field in result.Properties())
                if (original[field.Name] is JObject old && field.Value is JObject next) Carry(old, next);
        }
        else Carry(original, result);
        File.WriteAllText(destination, result.ToString(Formatting.None));
    }
}
