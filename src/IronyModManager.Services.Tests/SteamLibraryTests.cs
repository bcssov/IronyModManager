using System;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using IronyModManager.Services.Registrations;
using IronyModManager.Shared;
using Xunit;

namespace IronyModManager.Services.Tests
{
    public class SteamLibraryTests
    {
        private const int App = 529340;

        [Theory]
        // listed in the lost library, held by a reachable library, expected
        [InlineData(true, null, true)]
        [InlineData(false, null, false)]
        // Steam can leave a listing behind. Only the app manifest proves the game is there.
        [InlineData(true, "listed", true)]
        [InlineData(true, "manifest", false)]
        [InlineData(true, "root", false)]
        public void Lost_library_is_expected_only_while_nothing_else_holds_the_game(bool listed, string held, bool expected)
        {
            Run((steam, lost, other) =>
            {
                Libraries(steam, (lost, listed), (other, held == "listed"));
                if (held is "manifest" or "root")
                    File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(held == "root" ? steam : other, "steamapps")).FullName, $"appmanifest_{App}.acf"), "");
                SteamDirectory.GetListedWorkshopDirectory(steam, App).Should().Equal(expected ? [Workshop(lost)] : Array.Empty<string>());
            });
        }

        // An unmounted disk can leave its empty mount point behind.
        [Fact]
        public void Empty_mount_point_is_not_a_reachable_library()
        {
            Run((steam, lost, other) =>
            {
                Libraries(steam, (lost, true));
                Directory.CreateDirectory(lost);
                SteamDirectory.GetListedWorkshopDirectory(steam, App).Should().Equal(Workshop(lost));
            });
        }

        [Fact]
        public void Unmounted_flag_does_not_hide_a_library()
        {
            Run((steam, lost, other) =>
            {
                Libraries(steam, (lost, true));
                var file = Path.Combine(steam, "config", "libraryfolders.vdf");
                File.WriteAllText(file, File.ReadAllText(file).Replace("\"apps\"", "\"mounted\" \"0\" \"apps\""));
                SteamDirectory.GetListedWorkshopDirectory(steam, App).Should().Equal(Workshop(lost));
                Directory.CreateDirectory(Workshop(lost));
                SteamDirectory.GetListedWorkshopDirectory(steam, App).Should().Equal(Workshop(lost));
            });
        }

        [Fact]
        public void Reconnected_library_without_workshop_mods_expects_nothing()
        {
            Run((steam, lost, other) =>
            {
                Libraries(steam, (lost, true));
                Directory.CreateDirectory(Path.Combine(lost, "steamapps"));
                SteamDirectory.GetListedWorkshopDirectory(steam, App).Should().BeEmpty();
            });
        }

        [Fact]
        public void No_steam_or_no_library_list_expects_nothing()
        {
            Run((steam, lost, other) =>
            {
                SteamDirectory.GetListedWorkshopDirectory(null, App).Should().BeEmpty();
                SteamDirectory.GetListedWorkshopDirectory("", App).Should().BeEmpty();
                SteamDirectory.GetListedWorkshopDirectory(Path.Combine(steam, "absent"), App).Should().BeEmpty();
                SteamDirectory.GetListedWorkshopDirectory(steam, App).Should().BeEmpty();
                // The old format has no app list, so it proves nothing.
                File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(steam, "steamapps")).FullName, "libraryfolders.vdf"),
                    $"\"LibraryFolders\" {{ \"1\" \"{Escape(lost)}\" }}");
                SteamDirectory.GetListedWorkshopDirectory(steam, App).Should().BeEmpty();
            });
        }

        private static string Workshop(string library) => Path.Combine(library, "steamapps", "workshop", "content", App.ToString());
        private static string Escape(string path) => path.Replace("\\", "\\\\");

        private static void Libraries(string steam, params (string Path, bool Listed)[] libraries) =>
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(steam, "config")).FullName, "libraryfolders.vdf"),
                "\"libraryfolders\" { " + string.Join(" ", libraries.Select((l, i) =>
                    $"\"{i}\" {{ \"path\" \"{Escape(l.Path)}\" \"apps\" {{ \"10\" \"1\" {(l.Listed ? $"\"{App}\" \"1\"" : "")} }} }}")) + " }");

        private static void Run(Action<string, string, string> test)
        {
            var root = Directory.CreateTempSubdirectory("irony-steam-");
            try
            {
                test(root.CreateSubdirectory("steam").FullName.StandardizeDirectorySeparator(), Path.Combine(root.FullName, "lost").StandardizeDirectorySeparator(),
                    root.CreateSubdirectory("other/steamapps").Parent!.FullName.StandardizeDirectorySeparator());
            }
            finally { root.Delete(true); }
        }
    }
}
