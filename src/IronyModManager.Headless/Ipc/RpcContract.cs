using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IronyModManager.Headless.Ipc;

internal sealed record ProtocolVersion([property: JsonRequired] int Major, [property: JsonRequired] int Minor);
internal sealed record InitializeParameters([property: JsonRequired] ProtocolVersion ProtocolVersion, string UpgradeToken = null);
internal sealed record CompleteOnboardingParameters([property: JsonRequired] string Mode,
    string Token, [property: JsonRequired] string CatalogRevision, [property: JsonRequired] string Locale,
    [property: JsonRequired] string Appearance);
internal sealed record EngineInfo(string Name, string Version, string Runtime, string Platform, string Architecture);
internal sealed record InitializeResult(ProtocolVersion ProtocolVersion, EngineInfo Engine, string[] Capabilities,
    int MaximumPayloadBytes, string CatalogRevision);
internal sealed record LocaleInfo(string Locale, string[] SupportedLocales, string CatalogRevision, string UiCulture);
internal sealed record SetLocaleParameters([property: JsonRequired] string Locale, [property: JsonRequired] string CatalogRevision);
internal sealed record SetAppearanceParameters([property: JsonRequired] string Appearance);
internal sealed record MergeTemplateParameters(string Mod = null, string Collection = null);
internal sealed record ShortcutParameters(System.Collections.Generic.Dictionary<string, string> Changes = null, bool Reset = false);
internal sealed record GameInfo(string Id, string Name);
internal sealed record WorkspaceParameters([property: JsonRequired] string GameId, [property: JsonRequired] bool Refresh);

internal sealed record SelectParameters([property: JsonRequired] string Stamp, [property: JsonRequired] string GameId);
internal sealed record DetectParameters([property: JsonRequired] string Stamp, [property: JsonRequired] string Folder, [property: JsonRequired] bool DataPicker);

internal sealed record PageParameters([property: JsonRequired] Guid WorkspaceId, [property: JsonRequired] long Revision,
    [property: JsonRequired] string GameId, [property: JsonRequired] string Search, [property: JsonRequired] string Sort,
    [property: JsonRequired] bool Descending, [property: JsonRequired] int Offset, [property: JsonRequired] int Limit, string Mode = null, Guid? Library = null);

internal sealed record DiscoverModsParameters([property: JsonRequired] string GameId);
internal sealed record ModInfo(string Name, string DescriptorFile);
internal sealed record DiscoverModsResult(string GameId, bool Authoritative, bool Locked, ModInfo[] Mods);
internal sealed record RpcError(int Code, string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object Data = null);
internal sealed record RpcSuccess(JsonElement Id, object Result)
{
    public string Jsonrpc => "2.0";
}
internal sealed record RpcFailure(JsonElement? Id, RpcError Error)
{
    public string Jsonrpc => "2.0";
}
internal sealed record RpcRequest(string Method, JsonElement? Id, string Key, JsonElement Parameters)
{
    public static bool TryParse(JsonElement message, out RpcRequest request)
    {
        request = null;
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("jsonrpc", out var version) ||
            version.ValueKind != JsonValueKind.String || version.GetString() != "2.0" ||
            !message.TryGetProperty("method", out var method) || method.ValueKind != JsonValueKind.String ||
            string.IsNullOrEmpty(method.GetString()))
        {
            return false;
        }

        var names = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        foreach (var property in message.EnumerateObject())
        {
            if (!names.Add(property.Name))
                return false;
        }

        string key = null;
        var hasId = message.TryGetProperty("id", out var id);
        if (hasId && !TryId(id, out key))
            return false;
        message.TryGetProperty("params", out var parameters);
        request = new(method.GetString(), hasId ? id.Clone() : null, key,
            parameters.ValueKind == JsonValueKind.Undefined ? default : parameters.Clone());
        return true;
    }

    public static bool TryId(JsonElement id, out string key)
    {
        key = id.ValueKind switch
        {
            JsonValueKind.String when id.GetString().Length <= 256 => "s:" + id.GetString(),
            JsonValueKind.Number when id.TryGetInt64(out var number) => "n:" + number.ToString(CultureInfo.InvariantCulture),
            JsonValueKind.Null => "null",
            _ => null
        };
        return key != null;
    }
}

internal sealed class RpcMethodException(RpcError error) : Exception(error.Message)
{
    public RpcError Error { get; } = error;
}
