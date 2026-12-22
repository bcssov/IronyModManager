using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;
using IronyModManager.IO.Common.Mods;
using IronyModManager.IO.Mods.Models.Paradoxos;
using Microsoft.Data.Sqlite;

namespace IronyModManager.IO.Mods;

internal sealed class CollectionDialects
{
    private readonly JsonDocumentOptions options = new() { AllowDuplicateProperties = false, MaxDepth = 24 };
    private string Text(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.Null) return null;
        return item.GetString() ?? throw new InvalidDataException();
    }

    private string Value(JsonElement item, string key) => item.TryGetProperty(key, out var value) ? Text(value) : null;

    private long? Id(JsonElement item, string key)
    {
        if (!item.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind == JsonValueKind.String && value.GetString() == "") return null;
        return long.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id : throw new InvalidDataException();
    }

    public PortableOrder Manifest(string text)
    {
        using var doc = JsonDocument.Parse(text, options);
        var root = doc.RootElement;
        var native = root.TryGetProperty("ironyFormat", out _);
        if (root.TryGetProperty("exportedlist", out _) || root.TryGetProperty("enabled_mods", out _)) throw new InvalidDataException();
        JsonElement[] Column(string name) => root.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null
            ? v.EnumerateArray().ToArray() : [];
        var descriptors = Column("Mods");
        if (!root.TryGetProperty("Mods", out var mods) || mods.ValueKind != JsonValueKind.Array ||
            root.TryGetProperty("playsets", out _) || root.TryGetProperty("mods", out _) || root.TryGetProperty("enabledMods", out _) || descriptors.Length > 50000) throw new InvalidDataException();
        var names = Column("ModNames");
        var paths = Column("ModPaths");
        var ids = Column("ModIds");
        var bundles = Column("BundleKeys");
        if (Math.Max(names.Length, Math.Max(ids.Length, paths.Length)) > descriptors.Length ||
            bundles.Length != 0 && (!native || bundles.Length != descriptors.Length) ||
            root.TryGetProperty("Members", out _)) throw new InvalidDataException();
        var rows = new PortableMember[descriptors.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            var source = i < ids.Length && ids[i].ValueKind != JsonValueKind.Null;
            rows[i] = new(Text(descriptors[i]), i < names.Length ? Text(names[i]) : null,
                i < paths.Length ? Text(paths[i]) : null, source ? Id(ids[i], "SteamId") : null,
                source ? Id(ids[i], "ParadoxId") : null,
                1 | (i < names.Length ? 2 : 0) | (i < paths.Length ? 4 : 0) | (i < ids.Length ? 8 : 0),
                source, bundles.Length == 0 ? null : Text(bundles[i]));
        }
        return new(native ? "native" : "legacy", Value(root, "Name"), Value(root, "Game"), rows,
            !root.TryGetProperty("PatchModEnabled", out var enabled) || enabled.GetBoolean());
    }

    public void WriteManifest(Stream stream, PortableOrder order)
    {
        var rows = order.Members;
        JsonSerializer.Serialize(stream, new
        {
            ironyFormat = NativeFormat.Collection, ironyFormatVersion = NativeFormat.Version,
            order.Game, order.Name, PatchModEnabled = order.Enabled, IsSelected = false,
            Mods = rows.Select(m => m.Descriptor),
            ModNames = rows.TakeWhile(m => (m.Fields & 2) != 0).Select(m => m.Name),
            // Local folders are private and mean nothing on another machine. V1 never exported them either.
            ModIds = rows.TakeWhile(m => (m.Fields & 8) != 0).Select(m => m.HasSource ? new { m.SteamId, m.ParadoxId } : null),
            BundleKeys = rows.Select(m => m.Bundle)
        });
    }

    public void Launcher(Stream stream, PortableOrder order)
    {
        JsonSerializer.Serialize(stream, new
        {
            game = order.Game, name = order.Name,
            mods = order.Members.Select((m, i) => new
            {
                displayName = m.Name, enabled = true, steamId = m.SteamId?.ToString(CultureInfo.InvariantCulture),
                pdxId = m.ParadoxId?.ToString(CultureInfo.InvariantCulture),
                position = order.Format == "launcherOld" ? (object)(4097 + i).ToString("x10") : i
            })
        });
    }

    public PortableOrder External(string text)
    {
        if (text.TrimStart().StartsWith('<'))
        {
            using var xml = XmlReader.Create(new StringReader(text), new XmlReaderSettings
                { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16777216 });
            var data = (ParadoxosExportedList)new XmlSerializer(typeof(ParadoxosExportedList)).Deserialize(xml);
            return Paradoxos(data.ExportedList, data.GameID, "paradoxosXml");
        }
        using var doc = JsonDocument.Parse(text, options);
        var root = doc.RootElement;
        var keys = root.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keys.Count != root.EnumerateObject().Count() || keys.Contains("ironyFormat") || keys.Contains("ironyFormatVersion") ||
            new[] { "mods", "exportedlist", "enabledMods", "enabled_mods", "playsets" }.Count(keys.Contains) != 1)
            throw new InvalidDataException();
        if (root.TryGetProperty("exportedlist", out var list))
        {
            var dto = new ParadoxosList { Name = Value(list,"name"),
                CustomOrder = list.TryGetProperty("customOrder", out var custom) && bool.Parse(custom.ToString()),
                Mod = list.GetProperty("mod").EnumerateArray().Select(m => new ParadoxosMod
                {
                    FileName = Value(m,"fileName"), ModName = Value(m,"modName"),
                    Order = m.TryGetProperty("order", out var order) ? int.Parse(order.ToString(), CultureInfo.InvariantCulture) : 0
                }).ToList() };
            return Paradoxos(dto, (int?)Id(root, "gameID") ?? 0, "paradoxosJson");
        }
        if (root.TryGetProperty("enabled_mods", out var mods))
            return new("dlc", "Paradox", null, mods.EnumerateArray().Select(x => new PortableMember(Text(x), null, null, null, null)).ToArray());
        if (root.TryGetProperty("enabledMods", out var content)) return Paths(content, "content");
        if (root.TryGetProperty("playsets", out var sets))
            return Paths(sets.EnumerateArray().Single(s => s.TryGetProperty("isActive", out var a) && a.ValueKind == JsonValueKind.True)
                .GetProperty("orderedListMods"), "playsets");
        var items = root.GetProperty("mods").EnumerateArray().ToArray();
        var old = items.Length > 0 && items[0].GetProperty("position").ValueKind == JsonValueKind.String;
        long Position(JsonElement item)
        {
            var pos = item.GetProperty("position");
            if (old) return long.Parse(pos.GetString(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            return pos.GetInt32();
        }
        var members = items.OrderBy(Position).Where(x => x.GetProperty("enabled").GetBoolean())
            .Select(x => new PortableMember(null, Value(x,"displayName"), null, Id(x,"steamId"), Id(x,"pdxId"))).ToArray();
        return new(old ? "launcherOld" : "launcher", Value(root,"name"), Value(root,"game") ?? throw new InvalidDataException(), members);
    }

    private PortableOrder Paths(JsonElement mods, string format) => new(format, "Paradox", null,
        mods.EnumerateArray().Select(m => new PortableMember(null, null, m.GetProperty("path").GetString()?.TrimEnd('/'), null, null)).ToArray());

    private PortableOrder Paradoxos(ParadoxosList list, int id, string format)
    {
        if (list?.Mod == null) throw new InvalidDataException();
        var mods = list.CustomOrder ? list.Mod.OrderByDescending(m => m.Order) :
            list.Mod.OrderByDescending(m => m.ModName, StringComparer.OrdinalIgnoreCase);
        return new(format, list.Name, id == 0 ? null : id.ToString(CultureInfo.InvariantCulture),
            mods.Select(m => new PortableMember(m.FileName.StartsWith("mod/", StringComparison.OrdinalIgnoreCase) ?
                m.FileName : "mod/" + m.FileName, m.ModName, null, null, null)).ToArray());
    }

    public PortableOrder Database(string path, bool beta, CancellationToken token)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2 }.ToString());
        db.Open();
        using var cancel = token.Register(() => SQLitePCL.raw.sqlite3_interrupt(db.Handle));
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA query_only=ON; BEGIN; SELECT name FROM playsets WHERE isActive=1 LIMIT 2";
        string name;
        using (var result = cmd.ExecuteReader())
        {
            if (!result.Read()) throw new InvalidDataException();
            name = result.GetString(0);
            if (result.Read()) throw new InvalidDataException();
        }
        cmd.CommandText = "SELECT m.gameRegistryId, m.displayName, m.dirPath, m.steamId, m.pdxId FROM playsets p JOIN playsets_mods pm ON pm.playsetId=p.id LEFT JOIN mods m ON pm.modId=m.id WHERE p.isActive=1 AND pm.enabled=1 ORDER BY pm.position LIMIT 50001";
        using var rows = cmd.ExecuteReader();
        var members = new List<PortableMember>();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            string Field(int i) => rows.IsDBNull(i) ? null : rows.GetString(i);
            long? Remote(int i) => long.TryParse(Field(i), out var value) && value > 0 ? value : null;
            members.Add(new(Field(0), Field(1), Field(2), Remote(3), Remote(4)));
        }
        return new(beta ? "beta" : "database", name, null, members.ToArray());
    }
}
