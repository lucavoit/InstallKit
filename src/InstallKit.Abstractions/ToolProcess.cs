using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace InstallKit
{
    /// <summary>Runs the command-line tools of the engines and collects what they print.</summary>
    static class ToolProcess
    {
        /// <summary>Fails with the output of the program unless it exits with 0. Returns that output.</summary>
        internal static string Run(string program, IEnumerable<string> arguments, string? directory = null, Action<IDictionary<string, string>>? configure = null)
        {
            var (exitCode, output) = Start(program, arguments, directory, configure);
            if (exitCode != 0)
                throw new InvalidOperationException($"{Path.GetFileName(program)} failed with exit code {exitCode}: {output}");
            return output;
        }

        internal static (int ExitCode, string Output) Start(string program, IEnumerable<string> arguments, string? directory = null, Action<IDictionary<string, string>>? configure = null)
        {
            // .NET Standard 2.0 has no argument list. Inside quotes only '"' and a '\' before one are special.
            var line = string.Join(" ", arguments.Select(a => "\"" + a.Replace("\\\"", "\\\\\"").Replace("\"", "\\\"") + "\""));
            var start = new ProcessStartInfo(program, line) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            if (directory != null)
                start.WorkingDirectory = directory;
            configure?.Invoke(start.Environment);

            var output = new StringBuilder();
            void Collect(object sender, DataReceivedEventArgs e)
            {
                if (e.Data != null)
                    lock (output) output.AppendLine(e.Data);
            }

            using (var process = new Process { StartInfo = start })
            {
                process.OutputDataReceived += Collect;
                process.ErrorDataReceived += Collect;
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                process.WaitForExit();
                return (process.ExitCode, output.ToString().Trim());
            }
        }
    }
}
