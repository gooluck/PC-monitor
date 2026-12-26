using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

internal static class FrameTraceProbe
{
    private static int Main(string[] args)
    {
        if (args.Length < 3 || args.Length > 4) return 2;
        if (args.Length == 4)
        {
            using (var diagnostics = Process.Start(new ProcessStartInfo(args[3],
                "--diagnostics \"" + args[2] + ".hardware\"") { UseShellExecute = false, CreateNoWindow = true }))
                if (!diagnostics.WaitForExit(12000)) diagnostics.Kill();
        }
        using (var target = Process.Start(new ProcessStartInfo(args[0],
            "--probe-windowed \"" + args[2] + ".window\"") { UseShellExecute = false }))
        {
            try
            {
                Thread.Sleep(400);
                using (var pid = Collect("--process_id " + target.Id + " --output_file \"" + args[2] + ".csv\"",
                    ".Pid", args[1]))
                using (var trace = Collect("--process_id " + target.Id + " --output_stdout --no_track_gpu --no_track_display", ".Fast", args[1]))
                using (var raw = File.Create(args[2] + ".stdout"))
                {
                    var pidErrors = pid.StandardError.ReadToEndAsync();
                    var output = trace.StandardOutput.BaseStream.CopyToAsync(raw);
                    var stderr = trace.StandardError.ReadToEndAsync();
                    if (!trace.WaitForExit(12000)) trace.Kill();
                    if (!pid.WaitForExit(1000)) pid.Kill();
                    output.Wait();
                    bool targetFinished = target.WaitForExit(5000);
                    File.WriteAllText(args[2] + ".log", "Target PID: " + target.Id
                        + Environment.NewLine + "Target exit: " + (targetFinished ? target.ExitCode.ToString() : "pending")
                        + Environment.NewLine + "PresentMon stdout exit: " + trace.ExitCode + Environment.NewLine + stderr.Result
                        + Environment.NewLine + "PresentMon file exit: " + pid.ExitCode + Environment.NewLine + pidErrors.Result);
                    return trace.ExitCode;
                }
            }
            finally { if (!target.HasExited) target.Kill(); }
        }
    }

    private static Process Collect(string arguments, string suffix, string executable)
    {
        return Process.Start(new ProcessStartInfo(executable, arguments + " --v1_metrics --no_console_stats "
            + "--no_track_input --timed 5 --terminate_after_timed --session_name HardwareMonitor.Raw."
            + Process.GetCurrentProcess().Id + suffix)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        });
    }
}
