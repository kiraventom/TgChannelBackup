using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Events;
using TgChannelBackup.Core;
using TgChannelBackup.Core.Downloader;

namespace TgChannelBackup.Cli;

public static class Program
{
    private const string APP_NAME = "TgChannelBackup";
    private const int EXIT_SUCCESS = 0;
    private const int EXIT_ERRORS = 2;

    public static async Task<int> Main(string[] args)
    {
        var envPath = Path.Combine(AppContext.BaseDirectory, DotNetEnv.Env.DEFAULT_ENVFILENAME);

        DotNetEnv.Env.Load(envPath);

        var builder = Host.CreateApplicationBuilder();

        var appDir = GetProjectDirPath();
        var logsDir = Path.Combine(appDir, "logs");
        Directory.CreateDirectory(logsDir);

        var loggerConfig = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Console(restrictedToMinimumLevel: LogEventLevel.Information)
            .WriteTo.File(
                Path.Combine(logsDir, "backup-.log"),
                restrictedToMinimumLevel: LogEventLevel.Information,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                fileSizeLimitBytes: 50_000_000,
                rollOnFileSizeLimit: true);

        var logger = loggerConfig.CreateLogger();

        WTelegram.Helpers.Log = (lvl, msg) => 
        {
            if (lvl is >= (int)LogEventLevel.Warning)
                logger.Write((LogEventLevel)lvl, msg);
        }; 

        var runOptions = BuildRunOptions(logger, args);
        if (runOptions is null)
            return 1;

        var backupPath = Path.Combine(appDir, "main.db");

        builder.Services
            .AddSerilog(logger)
            .AddSingleton<IRunOptions>(runOptions)
            .AddSingleton<IDownloadOptions>(runOptions)
            .AddSingleton<BackupRunStats>()
            .AddSingleton<BackupDb>(c => new BackupDb(backupPath))
            .AddSingleton<TelegramService>()
            .AddSingleton<PhotoDownloader>()
            .AddSingleton<DocumentDownloader>()
            .AddSingleton<MessageProcessor>()
            .AddHostedService<BackupWorker>();

        using var host = builder.Build();

        await host.RunAsync();

        var stats = host.Services.GetRequiredService<BackupRunStats>();
        logger.Information(
            "Backup finished: {processed} processed, {written} written, {mismatches} hash mismatches, {errors} errors, {retried} recovered after retry, {pending} pending retries checked, {pendingRecovered} pending retries recovered",
            stats.Processed, stats.Written, stats.Mismatches, stats.Errors, stats.RetriedSuccess, stats.PendingRetries, stats.PendingRecovered);

        return stats.Errors > 0 ? EXIT_ERRORS : EXIT_SUCCESS;
    }

    private static string GetProjectDirPath()
    {
        if (OperatingSystem.IsWindows())
        {
            var appDataDirPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appDataDirPath, APP_NAME);
        }

        var homeDirPath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(homeDirPath, ".local", "share", APP_NAME);
    }

    // TODO CheckCommand
    private static RunOptions BuildRunOptions(ILogger logger, string[] args)
    {
        var channel = new Option<long>("--channel", "-c") 
        { 
            Required = true,
            Description = "ID of channel to backup. Required"
        };

        var target = new Option<string>("--target", "-t")
        {
            Description = "Specify directory to save files to. If not specified, current directory will be selected"
        }.AcceptLegalFilePathsOnly();

        var start = new Option<long?>("--start", "-s")
        {
            Description = "Continue from specific message ID"
        };

        var dryRun = new Option<bool>("--dry", "-d")
        {
            Description = "Do everything exactly the same except writing files"
        };

        var reconcile = new Option<bool>("--reconcile", "-r")
        {
            Description = "Overwrite instead of ignore on hash mismatch"
        };

        var rootCommand = new RootCommand()
        {
            channel, target, start, dryRun, reconcile
        };

        var parseResult = rootCommand.Parse(args);
        foreach (var error in parseResult.Errors)
            logger.Fatal(error.Message);

        if (parseResult.Errors.Any())
            return null;

        var channelValue = parseResult.GetRequiredValue(channel);
        var targetValue = parseResult.GetValue(target);
        var startValue = parseResult.GetValue(start);
        var dryRunValue = parseResult.GetValue(dryRun);
        var reconcileValue = parseResult.GetValue(reconcile);

        if (string.IsNullOrEmpty(targetValue))
            targetValue = Environment.CurrentDirectory;

        return new RunOptions() 
        { 
            ChannelId = channelValue, 
            TargetDir = targetValue, 
            StartId = startValue, 
            DryRun = dryRunValue,
            Reconcile = reconcileValue
        };
    }
}
