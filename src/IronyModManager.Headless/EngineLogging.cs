using System;
using System.IO;
using System.Runtime.InteropServices;
using NLog;
using NLog.Common;
using NLog.Config;
using NLog.Layouts;
using NLog.Targets;

namespace IronyModManager.Headless;

internal sealed class EngineLogging : IDisposable
{
    private const string StderrLayout = "${message}";
    private const string CliStderrLayout = "${message} ${exception:format=tostring}";

    private readonly EngineLogger logger;

    public EngineLogging(bool ipc)
    {
        InternalLogger.LogToConsoleError = true;
        InternalLogger.LogLevel = LogLevel.Warn;
        LogManager.ThrowConfigExceptions = true;

        var stderrLayout = ipc ? StderrLayout : CliStderrLayout;
        try
        {
            var configuration = new XmlLoggingConfiguration(Path.Combine(AppContext.BaseDirectory, "nlog.config"));
            var file = configuration.FindTargetByName<FileTarget>("engineFile");
            var stderr = configuration.FindTargetByName<ConsoleTarget>("engineStderr");
            var stderrRule = configuration.FindRuleByName("engineStderr");
            if (file == null || stderr == null || stderrRule == null || configuration.FindRuleByName("engineFile") == null)
            {
                throw new NLogConfigurationException("The engine file and stderr targets are required.");
            }

            // This is a separate host diagnostic namespace, never the active or staged profile.
            var diagnosticRoot = Environment.GetEnvironmentVariable("IRONY_ENGINE_DIAGNOSTICS_ROOT");
            if (string.IsNullOrEmpty(diagnosticRoot))
            {
                diagnosticRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }
            if (!Path.IsPathFullyQualified(diagnosticRoot))
            {
                throw new IOException("The engine diagnostics root must be an absolute path.");
            }

            configuration.Variables["diagnosticRoot"] = new Layout<string>(Path.GetFullPath(diagnosticRoot));
            configuration.Variables["engineVersion"] = new Layout<string>(ThisAssembly.AssemblyInformationalVersion);
            configuration.Variables["osDescription"] = new Layout<string>(RuntimeInformation.OSDescription);
            configuration.Variables["runtimeIdentifier"] = new Layout<string>(RuntimeInformation.RuntimeIdentifier);
            stderr.StdErr = true;
            stderr.Layout = stderrLayout;
#if DEBUG
            stderrRule.SetLoggingLevels(LogLevel.Info, LogLevel.Fatal);
            file.MaxArchiveDays = 0;
#endif
            LogManager.Configuration = configuration;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NLogConfigurationException or ArgumentException)
        {
            Console.Error.WriteLine("Engine logging configuration unavailable. Using stderr only: " + exception.GetType().Name);
            var fallback = new LoggingConfiguration();
            var stderr = new ConsoleTarget("engineStderr") { StdErr = true, Layout = stderrLayout };
#if DEBUG
            fallback.AddRule(LogLevel.Info, LogLevel.Fatal, stderr);
#else
            fallback.AddRule(LogLevel.Error, LogLevel.Fatal, stderr);
#endif
            LogManager.Configuration = fallback;
        }

        logger = new EngineLogger();
        logger.Info("Engine logging initialized.");
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
    }

    public void Dispose()
    {
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        logger.Info("Engine shutdown complete.");
        LogManager.Shutdown();
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs args)
    {
        if (args.IsTerminating && args.ExceptionObject is Exception exception)
        {
            logger.Fatal(exception, "Unhandled engine exception: " + exception.GetType().Name);
            LogManager.Flush();
        }
    }
}
