using Figgle;
using Figgle.Fonts;
using Microsoft.Extensions.Logging;
using NReco.Logging.File;
using System;
using System.Collections.Generic;
using System.IO;

namespace CustomLogger
{
    public static class LoggerAccessor
    {
        public static ILogger Logger { get; set; }

        public static FileLoggerProvider _fileLogger = null;

        private static readonly Dictionary<LogLevel, List<Action<string, object[]>>> _postLogActions
            = new Dictionary<LogLevel, List<Action<string, object[]>>>
            {
                [LogLevel.Information] = new List<Action<string, object[]>>(),
                [LogLevel.Warning] = new List<Action<string, object[]>>(),
                [LogLevel.Error] = new List<Action<string, object[]>>(),
                [LogLevel.Critical] = new List<Action<string, object[]>>(),
                [LogLevel.Debug] = new List<Action<string, object[]>>()
            };

        public static void RegisterPostLogAction(LogLevel level, Action<string, object[]> action)
        {
            if (_postLogActions.ContainsKey(level))
                _postLogActions[level].Add(action);
        }

        private static void RunPostLogActions(LogLevel level, string message, object[] args = null)
        {
            if (_postLogActions.TryGetValue(level, out var actions))
            {
                foreach (var action in actions)
                {
                    try
                    {
                        action?.Invoke(message, args ?? Array.Empty<object>());
                    }
                    catch
                    {
                    }
                }
            }
        }

        public static void SetupLogger(string project, string CurrentDir)
        {
            const string logsDir = "logs";

            string logfilePath = Path.Combine(CurrentDir, $"{logsDir}/{project}.log");

            try
            {
                Console.Title = project;
                Console.CursorVisible = false;
                Console.Clear();
            }
            catch // If a background or windows service, will assert.
            {

            }

            RenderFiggle(FiggleFonts.IsometricSmall, project);

            ILoggerFactory factory = LoggerFactory.Create(builder =>
            {
                builder.AddSimpleConsole(options =>
                {
                    options.SingleLine = true;
                    options.TimestampFormat = "[MM-dd-yyyy HH:mm:ss] ";
                });
            });

            try
            {
                if (File.Exists(logfilePath))
                    using (FileStream stream = File.Open(logfilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }

                Directory.CreateDirectory(Path.Combine(CurrentDir, logsDir));

                // GT4SpecII-Server: the log is bounded. It was 100 files of 2 GB (200 GB before the oldest went): anyone who
                // reaches the server makes it write lines (every connection does), so the log could fill the disk.
                // GTB_LOG_FILE_MB (64) per file, GTB_LOG_FILES (8) kept: 512 MiB at most by default.
                long fileMb = int.TryParse(Environment.GetEnvironmentVariable("GTB_LOG_FILE_MB"), out int mb) && mb > 0 ? Math.Min(mb, 2047) : 64;
                int files = int.TryParse(Environment.GetEnvironmentVariable("GTB_LOG_FILES"), out int nf) && nf > 0 ? Math.Min(nf, 100) : 8;
                factory.AddProvider(_fileLogger = new FileLoggerProvider(logfilePath, new FileLoggerOptions()
                {
                    UseUtcTimestamp = true,
                    Append = false,
                    FileSizeLimitBytes = fileMb * 1024 * 1024,
                    MaxRollingFiles = files
                }));
            }
            catch { }

            Logger = factory.CreateLogger(project);
        }

        private static void RenderFiggle(FiggleFont font, string s, int? smushOverride = null)
        {
            Console.WriteLine(font.Render(s, smushOverride));
        }

#pragma warning disable
        public static void LogInfo(string message)
        {
            Logger.LogInformation(message);
            RunPostLogActions(LogLevel.Information, message);
        }

        public static void LogInfo(object message) => LogInfo(message.ToString());
        public static void LogInfo(string message, params object[] args)
        {
            Logger.LogInformation(message, args);
            RunPostLogActions(LogLevel.Information, message, args);
        }

        public static void LogInfo(object message, params object[] args) => LogInfo(message.ToString(), args);

        public static void LogWarn(string message)
        {
            Logger.LogWarning(message);
            RunPostLogActions(LogLevel.Warning, message);
        }

        public static void LogWarn(object message) => LogWarn(message.ToString());
        public static void LogWarn(string message, params object[] args)
        {
            Logger.LogWarning(message, args);
            RunPostLogActions(LogLevel.Warning, message, args);
        }

        public static void LogWarn(object message, params object[] args) => LogWarn(message.ToString(), args);

        public static void LogError(string message)
        {
            Logger.LogError(message);
            RunPostLogActions(LogLevel.Error, message);
        }

        public static void LogError(object message) => LogError(message.ToString());
        public static void LogError(string message, params object[] args)
        {
            Logger.LogError(message, args);
            RunPostLogActions(LogLevel.Error, message, args);
        }

        public static void LogError(object message, params object[] args) => LogError(message.ToString(), args);

        public static void LogError(Exception exception)
        {
            Logger.LogCritical(exception.ToString());
            RunPostLogActions(LogLevel.Critical, exception.ToString());
        }

        public static void LogDebug(string message)
        {
            Logger.LogDebug(message);
            RunPostLogActions(LogLevel.Debug, message);
        }

        public static void LogDebug(object message) => LogDebug(message.ToString());
        public static void LogDebug(string message, params object[] args)
        {
            Logger.LogDebug(message, args);
            RunPostLogActions(LogLevel.Debug, message, args);
        }

        public static void LogDebug(object message, params object[] args) => LogDebug(message.ToString(), args);

#pragma warning restore
    }
}
