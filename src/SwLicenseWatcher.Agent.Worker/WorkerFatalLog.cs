using System.Diagnostics;
using Microsoft.Extensions.Options;

namespace SwLicenseWatcher.Agent.Worker;

internal static class WorkerFatalLog
{
    internal const string FileName = "worker-fatal.log";

    private const long MaxBytes = 1024 * 1024;

    internal static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "SwLicenseWatcher",
        "state",
        FileName);

    internal static void Register()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var exception = args.ExceptionObject as Exception
                ?? new InvalidOperationException(args.ExceptionObject?.ToString() ?? "Unknown unhandled exception.");
            Write(exception);
        };
    }

    internal static void Write(Exception exception) => Write(exception, DefaultPath);

    internal static void Write(Exception exception, string path)
    {
        Append(path, exception);
        TryWriteEventLog(exception);
    }

    internal static bool IsConfigurationError(Exception exception)
    {
        if (exception is AggregateException aggregate)
        {
            return aggregate.Flatten().InnerExceptions.Any(IsConfigurationError);
        }

        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is OptionsValidationException)
            {
                return true;
            }
        }

        return false;
    }

    internal static void Append(string path, Exception exception)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var info = new FileInfo(path);
            if (info.Exists && info.Length > MaxBytes)
            {
                return;
            }

            File.AppendAllText(
                path,
                $"{DateTimeOffset.UtcNow:O}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryWriteEventLog(Exception exception)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            EventLog.WriteEntry(
                "SwLicenseWatcher.Agent.Worker",
                exception.ToString(),
                EventLogEntryType.Error);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }
}
