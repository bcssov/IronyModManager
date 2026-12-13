using System;
using System.IO;
using Newtonsoft.Json;

namespace IronyModManager.Shared;

// A positive match is final even when the remaining document cannot be read.
public static class CompatibilityIdentity
{
    public static bool Matches(TextReader input, string property, string identity)
    {
        using var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None, MaxDepth = null, CloseInput = false };
        try
        {
            if (!reader.Read() || reader.TokenType != JsonToken.StartObject)
            {
                return false;
            }

            while (reader.Read())
            {
                if (reader.Depth == 0)
                {
                    break;
                }

                if (reader.Depth == 1 && reader.TokenType == JsonToken.PropertyName &&
                    string.Equals((string)reader.Value, property, StringComparison.Ordinal))
                {
                    if (reader.Read() && reader.Depth == 1 && reader.TokenType == JsonToken.String &&
                        string.Equals((string)reader.Value, identity, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
        }
        catch (JsonReaderException)
        {
            // Let the legacy reader apply its existing malformed-input policy.
        }

        return false;
    }
}
