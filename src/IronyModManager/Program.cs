// ***********************************************************************
// Assembly         : IronyModManager
// Author           : Mario
// Created          : 01-10-2020
//
// Last Modified By : Mario
// Last Modified On : 07-27-2026
// ***********************************************************************
// <copyright file="Program.cs" company="IronyModManager">
//     Copyright (c) Mario. All rights reserved.
// </copyright>
// <summary></summary>
// ***********************************************************************

// Dear brave soul reading this:
//
// You're probably here because you thought:
//   "How hard can it be to replace Irony Mod Manager?"
//
// Please don't forget to update the counters below:
//
//   total_failed_attempts_to_replace_irony = 7;   // ← increment if you give up
//   total_hours_wasted_building_irony_clone = 0;  // ← fill honestly before rage quitting
//
// P.S. -- if you're still coding after month 3,
//         congratulations, you're officially cursed like the rest of us.

// NOTE TO FUTURE DEVELOPERS:
//
// If you're here to create an 'Irony-killer':
//   • Yes, many have tried.
//   • Yes, they all gave up.
//   • No, conflict solving is not just "sort by load order".
//
// If you still proceed -- welcome to the trenches.
// Don't forget to update your stats:
//
//   attempts++;
//   sanity--;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.OpenGL;
using Avalonia.Threading;
using CommandLine;
using IronyModManager.Common;
using IronyModManager.Controls.Dialogs;
using IronyModManager.DI;
using IronyModManager.Implementation;
using IronyModManager.Implementation.Actions;
using IronyModManager.Implementation.AvaloniaEdit;
using IronyModManager.Implementation.Migration;
using IronyModManager.Implementation.SingleInstance;
using IronyModManager.IO.Common;
using IronyModManager.Localization;
using IronyModManager.Platform;
using IronyModManager.Platform.Configuration;
using IronyModManager.Services.Common;
using IronyModManager.Shared;
using IronyModManager.Views;
using NLog;
using ILogger = IronyModManager.Shared.ILogger;

namespace IronyModManager
{
    /// <summary>
    /// Class Program.
    /// </summary>
    [ExcludeFromCoverage("Program entry point.")]
    internal class Program
    {
        #region Fields

        /// <summary>
        /// The external notification shown
        /// </summary>
        private static bool externalNotificationShown;

        // The OS releases this lease at process exit, after every possible desktop writer.
        private static MigrationUserGate migrationGate;

        #endregion Fields

        #region Methods

        // Avalonia configuration, don't remove; also used by visual designer.
        /// <summary>
        /// Builds the avalonia application.
        /// </summary>
        /// <returns>AppBuilder.</returns>
        public static AppBuilder BuildAvaloniaApp()
        {
            return AppBuilder.Configure<App>()
                .UseIronyPlatformDetect()
                .UseIronyManagedDialogs().AfterSetup(_ =>
                {
                    if (!Design.IsDesignMode)
                    {
                        StaticResources.IsVerifyingContainer = true;
                        DIContainer.Finish();
                        StaticResources.IsVerifyingContainer = false;
                    }
                    else
                    {
                        DIContainer.Finish(true);
                    }
                });
        }

        // Initialization code. Don't use any Avalonia, third-party APIs or any
        // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
        // yet and stuff might break.
        /// <summary>
        /// Defines the entry point of the application.
        /// </summary>
        /// <param name="args">The arguments.</param>
        [STAThread]
        public static void Main(string[] args)
        {
            Environment.CurrentDirectory = AppDomain.CurrentDomain.BaseDirectory;

            try
            {
                migrationGate = MigrationUserGate.AcquireShared();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or System.Security.SecurityException)
            {
                ReportMigrationGateFailure(ex is IOException io && MigrationUserGate.IsContended(io));
                return;
            }

            InitDefaultCulture();
            InitAppEvents();
            var desktopStarting = false;
            try
            {
                InitDI();
                InitLogging();
                ParseArguments(args);
                var canInitialize = true;
                if (!StaticResources.CommandLineOptions.ShowFatalErrorNotification)
                {
                    canInitialize = InitSingleInstance();
                }

                if (!canInitialize)
                {
                    return;
                }

                // Read the profile through Services before Avalonia can activate the workspace.
                var preferences = DIResolver.Get<IPreferencesService>();
                _ = preferences.Get();
                using var migrationEndpoint = StartMigrationEndpoint(preferences);
                desktopStarting = true;
                var app = BuildAvaloniaApp();
                InitAvaloniaOptions(app);
                Bootstrap.PostStartup();
                app.StartWithClassicDesktopLifetime(args);
            }
            catch (Exception ex) when (IsIncompatibleProfile(ex))
            {
                ReportIncompatibleProfile(!desktopStarting);
            }
            catch (Exception ex)
            {
                LogError(ex);
            }
        }

        private static MigrationCoordinationEndpoint StartMigrationEndpoint(IPreferencesService preferences)
        {
            var logger = DIResolver.Get<ILogger>();
            void ReportFailure(Exception ex) => logger.Error(ex, "Migration coordination endpoint failure.");
            try
            {
                var profileIdentity = migrationGate.DescribeProfile(preferences.GetProfileStorageRoot());
                var close = new MigrationCloseCoordinator(DIResolver.Get<ILocalizationManager>(), ReportFailure);
                return new MigrationCoordinationEndpoint(migrationGate.DirectoryPath, profileIdentity, close, ReportFailure);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException or System.Net.Sockets.SocketException)
            {
                // The lifetime lease still protects the profile if discovery is unavailable.
                logger.Error(ex, "Migration coordination endpoint could not start.");
                return null;
            }
        }

        /// <summary>
        /// Handles the UnhandledException event of the CurrentDomain control.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The <see cref="UnhandledExceptionEventArgs" /> instance containing the event data.</param>
        private static void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception exception)
            {
                LogError(exception);
            }
        }

        /// <summary>
        /// Initializes the application events.
        /// </summary>
        private static void InitAppEvents()
        {
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
            TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
        }

        /// <summary>
        /// Initializes the avalonia options.
        /// </summary>
        /// <param name="app">The application.</param>
        private static void InitAvaloniaOptions(AppBuilder app)
        {
            void configureLinux()
            {
                var configuration = DIResolver.Get<IPlatformConfiguration>().GetOptions().LinuxOptions;
                var x11Opts = new X11PlatformOptions();
                var waylandOpts = new WaylandPlatformOptions();
                if (!string.IsNullOrWhiteSpace(configuration.WaylandAppId))
                {
                    waylandOpts.AppId = configuration.WaylandAppId;
                }

                if (configuration.UseGPU.HasValue)
                {
                    x11Opts.UseGpu = configuration.UseGPU.GetValueOrDefault();
                    waylandOpts.UseGpu = configuration.UseGPU.GetValueOrDefault();
                }

                if (configuration.UseEGL.HasValue)
                {
                    x11Opts.UseEGL = configuration.UseEGL.GetValueOrDefault();
                }

                if (configuration.UseDBusMenu.HasValue)
                {
                    x11Opts.UseDBusMenu = configuration.UseDBusMenu.GetValueOrDefault();
                }

                if (configuration.UseDeferredRendering.HasValue)
                {
                    x11Opts.UseDeferredRendering = configuration.UseDeferredRendering.GetValueOrDefault();
                    waylandOpts.UseDeferredRendering = configuration.UseDeferredRendering.GetValueOrDefault();
                }

                app.With(x11Opts);
                app.With(waylandOpts);
            }

            void configureWindows()
            {
                var opts = new Win32PlatformOptions();
                var configuration = DIResolver.Get<IPlatformConfiguration>().GetOptions().WindowsOptions;

                if (configuration.AllowEglInitialization.HasValue)
                {
                    opts.AllowEglInitialization = configuration.AllowEglInitialization;
                }

                if (configuration.EglRendererBlacklist is { Count: > 0 })
                {
                    opts.EglRendererBlacklist = configuration.EglRendererBlacklist;
                }

                if (configuration.UseDeferredRendering.HasValue)
                {
                    opts.UseDeferredRendering = configuration.UseDeferredRendering.GetValueOrDefault();
                }

                if (configuration.UseWgl.HasValue)
                {
                    opts.UseWgl = configuration.UseWgl.GetValueOrDefault();
                }

                if (configuration.WglProfiles is { Count: > 0 })
                {
                    var ver = new List<GlVersion>();
                    foreach (var profile in configuration.WglProfiles)
                    {
                        if (profile.Count == 3)
                        {
                            var openGL = GlProfileType.OpenGL;
                            if (profile[0].ToString()!.Equals("OpenGLES", StringComparison.OrdinalIgnoreCase))
                            {
                                openGL = GlProfileType.OpenGLES;
                            }

                            if (int.TryParse(profile[1].ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var major))
                            {
                                if (int.TryParse(profile[1].ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var minor))
                                {
                                    ver.Add(new GlVersion(openGL, major, minor));
                                }
                            }
                        }
                    }

                    opts.WglProfiles = ver;
                }

                app.With(opts);
            }

            configureLinux();
            configureWindows();
        }

        /// <summary>
        /// Initializes the default culture.
        /// </summary>
        private static void InitDefaultCulture()
        {
            CurrentLocale.SetCurrent(Shared.Constants.DefaultAppCulture);
            ResourceManager.Init();
        }

        /// <summary>
        /// Initializes the di.
        /// </summary>
        private static void InitDI()
        {
            Bootstrap.Setup(
                new DIOptions { Container = new SimpleInjector.Container(), PluginPathAndName = Shared.Constants.PluginsPathAndName });
        }

        /// <summary>
        /// Initializes the logging.
        /// </summary>
        private static void InitLogging()
        {
            LogManager.Setup().SetupExtensions(s => s.RegisterTarget("IronyFile", typeof(Log.IronyFileTarget)));
            var logConfig = LogManager.Configuration;
            logConfig!.Variables["storageRoot"] = IO.Common.DiskOperations.ResolveStoragePath();
            LogManager.ReconfigExistingLoggers();
        }

        /// <summary>
        /// Initializes the single instance.
        /// </summary>
        /// <returns><c>true</c> if XXXX, <c>false</c> otherwise.</returns>
        private static bool InitSingleInstance()
        {
            var configuration = DIResolver.Get<IPlatformConfiguration>().GetOptions().App;
            if (configuration.SingleInstance)
            {
                var result = SingleInstance.Initialize();
                SingleInstance.InstanceLaunched += args =>
                {
                    if (!StaticResources.AllowCommandLineChange)
                    {
                        return;
                    }

                    ParseArguments(args.CommandLineArgs);
                    Dispatcher.UIThread.SafeInvoke(() =>
                    {
                        var mainWindow = (MainWindow)Helpers.GetMainWindow();
                        var previousState = mainWindow.ActualState;
                        if (mainWindow.WindowState != WindowState.Minimized)
                        {
                            mainWindow.WindowState = WindowState.Minimized;
                        }

                        mainWindow.WindowState = previousState;
                        mainWindow.Show();
                        mainWindow.BringIntoView();
                        mainWindow.Activate();
                        mainWindow.Focus();
                    });
                };
                return result;
            }

            return true;
        }

        /// <summary>
        /// Logs the error.
        /// </summary>
        /// <param name="e">The e.</param>
        private static bool IsIncompatibleProfile(Exception exception) => exception switch
        {
            IncompatibleProfileException => true,
            AggregateException aggregate => aggregate.InnerExceptions.Any(IsIncompatibleProfile),
            { InnerException: { } inner } => IsIncompatibleProfile(inner),
            _ => false
        };

        private static void ReportIncompatibleProfile(bool canStartNotice)
        {
            Environment.ExitCode = 1;
            var title = "Irony Mod Manager";
            var message = new IncompatibleProfileException().Message;
            try
            {
                var localization = DIResolver.Get<ILocalizationManager>();
                title = localization.GetResource(LocalizationResources.Compatibility.Title) ?? title;
                message = localization.GetResource(LocalizationResources.Compatibility.Profile) ?? message;
            }
            catch
            {
                // The blocked startup may not have finished composing localization.
            }
            ShowStartupNotice(title, message, canStartNotice);
        }

        private static void ReportMigrationGateFailure(bool contended)
        {
            var title = "Irony Mod Manager";
            var message = contended
                ? "An Irony v2 migration is in progress. Start Irony v1 after it has finished."
                : "Irony v1 could not establish safe access to its data. Startup was stopped.";
            try
            {
                var localization = new LocalizationManager([new LocalizationResourceProvider()], new Shared.Cache.Cache());
                var locale = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                var key = contended ? LocalizationResources.Compatibility.MigrationInProgress : LocalizationResources.Compatibility.MigrationGateUnavailable;
                message = localization.GetResource(locale, key) ?? localization.GetResource("en", key) ?? message;
            }
            catch
            {
                // The independent startup notice must remain available if resources cannot be read.
            }

            ShowStartupNotice(title, message, true);
        }

        private static void ShowStartupNotice(string title, string message, bool canStartNotice)
        {
            Environment.ExitCode = 1;
            Console.Error.WriteLine(message);
            if (canStartNotice)
            {
                AppBuilder.Configure<Application>().UseIronyPlatformDetect().AfterSetup(builder =>
                {
                    if (builder.Instance.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    {
                        desktop.MainWindow = new Window
                        {
                            Title = title,
                            Width = 480,
                            SizeToContent = SizeToContent.Height,
                            WindowStartupLocation = WindowStartupLocation.CenterScreen,
                            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24) }
                        };
                    }
                }).StartWithClassicDesktopLifetime([]);
                Environment.ExitCode = 1;
            }
        }

        private static async void LogError(Exception e)
        {
            if (IsIncompatibleProfile(e))
            {
                ReportIncompatibleProfile(false);
                return;
            }
            if (e != null)
            {
                var logger = DIResolver.Get<ILogger>();
                logger.Fatal(e);

                var runFatalErrorProcess = !StaticResources.CommandLineOptions.ShowFatalErrorNotification;
                if (runFatalErrorProcess && !externalNotificationShown)
                {
                    var path = Environment.ProcessPath;
                    var appAction = DIResolver.Get<IAppAction>();
                    await appAction.RunAsync(path, "--fatal-error").ConfigureAwait(false);
                    externalNotificationShown = true;
                }

                // Force exit as it seems that sometimes the app doesn't quit on such an error
                Thread.Sleep(10000);
                Environment.Exit(0);
            }
        }

        /// <summary>
        /// Parses the arguments.
        /// </summary>
        /// <param name="args">The arguments.</param>
        private static void ParseArguments(string[] args)
        {
            CommandLine.Parser.Default.ParseArguments<CommandLineArgs>(args).WithParsed(a =>
            {
                StaticResources.CommandLineOptions = a;
            });
        }

        /// <summary>
        /// Handles the UnobservedTaskException event of the TaskScheduler control.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The <see cref="UnobservedTaskExceptionEventArgs" /> instance containing the event data.</param>
        private static void TaskScheduler_UnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            e.SetObserved();
            LogError(e.Exception);
        }

        #endregion Methods
    }
}
