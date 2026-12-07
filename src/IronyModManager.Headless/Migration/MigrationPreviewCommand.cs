using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IronyModManager.Headless.Migration;

internal sealed class MigrationPreviewCommand
{
    public const string Usage = "migration-preview SOURCE [--schema MAJOR.MINOR] [--mod-root GAME DIRECTORY]...";

    public int Execute(string[] args)
    {
        if (args is ["--help"])
        {
            Console.WriteLine(Usage);
            return 0;
        }
        if (args.Length == 0)
        {
            throw new ArgumentException(Usage);
        }

        string schema = null;
        var roots = new List<ModRoot>();
        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--schema" when schema == null && i + 1 < args.Length:
                    schema = args[++i];
                    break;
                case "--mod-root" when i + 2 < args.Length:
                    roots.Add(new(args[++i], args[++i]));
                    break;
                default:
                    throw new ArgumentException(Usage);
            }
        }

        var preview = new MigrationPreviewReader().Inspect(args[0], schema, roots);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        Console.WriteLine(JsonSerializer.Serialize(preview, options));
        return preview.Profile != null ? 0 : 1;
    }
}
