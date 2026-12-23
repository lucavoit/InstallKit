using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace InstallKit.Nfpm
{
    /// <summary>Builds .deb and .rpm packages with nFPM, on Windows or Linux.</summary>
    public sealed class NfpmEngine : ILinuxEngine
    {
        /// <summary>Environment variable with the path of an nfpm program to use instead of the bundled one.</summary>
        public const string PathVariable = "INSTALLKIT_NFPM_PATH";

        public string Name => "nFPM";

        public IReadOnlyCollection<LinuxFormat> Formats { get; } = new[] { LinuxFormat.Deb, LinuxFormat.Rpm };

        public string BuildPackage(LinuxPackageDefinition package, LinuxFormat format, InstallerContext context)
        {
            var work = Path.Combine(context.IntermediateDirectory, "nfpm", package.ResolvedPackageName);
            Directory.CreateDirectory(work);

            var config = Path.Combine(work, format.ToString().ToLowerInvariant() + ".json");
            File.WriteAllText(config, NfpmConfig.Create(package, format, context, work), new UTF8Encoding(false));

            var output = Path.Combine(context.OutputDirectory, NfpmConfig.FileName(package, format, context));
            if (File.Exists(output))
                File.Delete(output);

            Run(FindProgram(), $"package --packager {format.ToString().ToLowerInvariant()} --config \"{config}\" --target \"{output}\"");
            return output;
        }

        static string FindProgram()
        {
            var windows = Path.DirectorySeparatorChar == '\\';
            var custom = Environment.GetEnvironmentVariable(PathVariable);
            var path = string.IsNullOrWhiteSpace(custom)
                ? Path.Combine(AppContext.BaseDirectory, "nfpm", windows ? "nfpm.exe" : "nfpm")
                : custom!;
            if (!File.Exists(path))
                throw new InvalidOperationException($"The nfpm program was not found at '{path}'. It comes with the InstallKit.Nfpm package; set {PathVariable} to use your own.");

            // NuGet packages do not keep the execute permission.
            if (!windows && string.IsNullOrWhiteSpace(custom))
                Run("chmod", $"+x \"{path}\"");
            return path;
        }

        static void Run(string program, string arguments)
        {
            var start = new ProcessStartInfo(program, arguments) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            start.EnvironmentVariables[NfpmConfig.DollarVariable] = "$";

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
                if (process.ExitCode != 0)
                    throw new InvalidOperationException($"{Path.GetFileName(program)} failed with exit code {process.ExitCode}: {output.ToString().Trim()}");
            }
        }
    }
}
