using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FullHWIDTempEngine
{
    public static class Program
    {
        private const int ATTACH_PARENT_PROCESS = -1;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        [STAThread]
        public static int Main(string[] args)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => HandleFatalUiException(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception ex)
                {
                    HandleFatalUiException(ex);
                }
            };
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                e.SetObserved();
            };

            if (args != null && args.Length > 0)
            {
                AttachConsole(ATTACH_PARENT_PROCESS);
                return RunCli(args);
            }

            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Unexpected UI error:\n{ex}",
                    "HWIDTempEngine Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return 1;
            }
        }

        private static int RunCli(string[] args)
        {
            string cmd = args[0].Trim().ToLowerInvariant();
            if (cmd == "--stage1-arm-revert")
            {
                return SequentialApplyPipeline.ExecuteStage1ArmRevert();
            }

            if (cmd == "--auto-revert-on-boot")
            {
                return SequentialApplyPipeline.ExecuteAutoRevertOnBoot();
            }

            EnsureConsoleAttached();

            int exitCode = 0;
            try
            {
                EngineRunner.PrintBanner();
                switch (cmd)
                {
                    case "--set-config":
                    case "--apply":
                        var outcome = EngineRunner.RunSetConfig();
                        Console.WriteLine($"\nSummary: {outcome.DiagnosticNote}");
                        exitCode = outcome.Succeeded ? 0 : 1;
                        break;

                    case "--clear-config":
                    case "--revert":
                        exitCode = EngineRunner.RunClearConfig();
                        break;

                    case "--status":
                        var statusResult = EngineRunner.RunStatus();
                        exitCode = statusResult.IsKernelReachable ? 0 : 1;
                        break;

                    case "--preview":
                        exitCode = EngineRunner.RunPreview();
                        break;

                    case "--dry-run":
                        exitCode = EngineRunner.RunDryRun();
                        break;

                    case "--self-check":
                        exitCode = EngineRunner.RunSelfCheck();
                        break;

                    case "--deep-report":
                        exitCode = EngineRunner.RunDeepReport();
                        break;

                    case "--deep-clean":
                        exitCode = RunDeepCleanCli(args);
                        break;

                    case "--verify-layout":
                        SharedContract.AssertLayout(verbose: true);
                        Console.WriteLine("[SharedContract] All managed size and field-offset checks passed.");
                        exitCode = 0;
                        break;

                    case "--help":
                    case "-h":
                    case "/?":
                        EngineRunner.PrintUsage();
                        exitCode = 0;
                        break;

                    default:
                        Console.WriteLine($"Unknown or disabled option: {args[0]}");
                        EngineRunner.PrintUsage();
                        exitCode = 1;
                        break;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"\n[ERROR] {ex.Message}");
                Console.Error.WriteLine(ex.ToString());
                exitCode = 1;
            }
            finally
            {
                if (!Console.IsInputRedirected && !Console.IsOutputRedirected && Environment.UserInteractive)
                {
                    Console.WriteLine("\nPress Enter to exit...");
                    Console.ReadLine();
                }
            }

            return exitCode;
        }

        private static int RunDeepCleanCli(string[] args)
        {
            CleanTier tier = CleanTier.Standard;
            string gameDir = BackupStore.LoadGameDirectory();
            bool quarantine = false;

            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i].ToLowerInvariant();
                if (arg == "--tier")
                {
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("[ERROR] --tier requires standard|aggressive|nuclear");
                        return 1;
                    }

                    string tierStr = args[++i].ToLowerInvariant();
                    tier = tierStr switch
                    {
                        "standard" => CleanTier.Standard,
                        "aggressive" => CleanTier.Aggressive,
                        "nuclear" => CleanTier.Nuclear,
                        _ => CleanTier.Standard
                    };
                    if (tierStr != "standard" && tierStr != "aggressive" && tierStr != "nuclear")
                    {
                        Console.Error.WriteLine($"[ERROR] Unknown tier '{tierStr}'. Use standard|aggressive|nuclear");
                        return 1;
                    }
                }
                else if (arg == "--game")
                {
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("[ERROR] --game requires a directory path");
                        return 1;
                    }

                    gameDir = args[++i];
                }
                else if (arg == "--quarantine")
                {
                    quarantine = true;
                }
            }

            if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            {
                Console.Error.WriteLine("[ERROR] Game directory not specified or does not exist. Use --game \"<path>\"");
                return 1;
            }

            return EngineRunner.RunDeepClean(tier, gameDir, quarantine);
        }

        private static void EnsureConsoleAttached()
        {
            if (Console.IsOutputRedirected)
            {
                return;
            }

            if (!NativeMethods.AttachConsole(NativeMethods.ATTACH_PARENT_PROCESS))
            {
                NativeMethods.AllocConsole();
            }
        }

        private static void HandleFatalUiException(Exception ex)
        {
            try
            {
                MessageBox.Show(
                    $"Unhandled error:\n{ex.Message}",
                    "HWIDTempEngine",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            catch
            {
                Console.Error.WriteLine($"[FATAL] {ex}");
            }
        }
    }
}
