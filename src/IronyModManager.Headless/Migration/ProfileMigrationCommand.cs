using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IronyModManager.Headless.Migration;

internal sealed class ProfileMigrationCommand
{
    public const string Usage = "migrate-profile SOURCE --profile-root DESTINATION_PARENT --expect TOKEN --confirm [--schema MAJOR.MINOR] [--steam-root DIRECTORY]";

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

        string steam = null;
        string schema = null;
        string parent = null;
        string token = null;
        var confirmed = false;
        for (var index = 1; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--steam-root" when steam == null && index + 1 < args.Length:
                    steam = Program.RequireSteamRoot(args[++index]);
                    break;
                case "--schema" when schema == null && index + 1 < args.Length:
                    schema = args[++index];
                    break;
                case "--profile-root" when parent == null && index + 1 < args.Length:
                    parent = args[++index];
                    break;
                case "--expect" when token == null && index + 1 < args.Length:
                    token = args[++index];
                    break;
                case "--confirm" when !confirmed:
                    confirmed = true;
                    break;
                default:
                    throw new ArgumentException(Usage);
            }
        }
        if (parent == null)
        {
            throw new ArgumentException(Usage);
        }

        using var gate = IO.Common.MigrationUserGate.AcquireExclusive();
        var result = new ProfileMigration().Execute(new(args[0], schema, parent, token, confirmed), steamRoot: steam, confirm: plan =>
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new
            {
                review = plan.Digest, source = plan.SourceDigest, collections = plan.Rows.Length, patches = plan.Slots.Length,
                warning = "One-way migration. Irony v1 can no longer manage converted collections and patches. Enter the review digest to confirm."
            }));
            return Console.ReadLine() == plan.Digest;
        });
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        Console.WriteLine(JsonSerializer.Serialize(result, options));
        return result.Status == MigrationStatus.Completed ? 0 : 1;
    }
}
