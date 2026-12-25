using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace InstallKit.PupNet
{
    /// <summary>
    /// Builds AppImages and Flatpaks with PupNet Deploy, on Linux. PupNet is a separate program (AGPL-3.0) that the user installs.
    /// </summary>
    public sealed class PupNetEngine : ILinuxEngine
    {
        /// <summary>Environment variable with the path of the pupnet program to use.</summary>
        public const string PathVariable = "INSTALLKIT_PUPNET_PATH";

        /// <summary>Set by the SDK: the folder of the tool manifest that pins PupNet.</summary>
        const string ToolRootVariable = "INSTALLKIT_PUPNET_TOOL_ROOT";

        /// <summary>Set by the SDK: the folder with appimagetool and the AppImage runtime.</summary>
        const string AppImageToolVariable = "INSTALLKIT_APPIMAGETOOL_DIR";

        public string Name => "PupNet";

        public IReadOnlyCollection<LinuxFormat> Formats { get; } = new[] { LinuxFormat.AppImage, LinuxFormat.Flatpak };

        public string BuildPackage(LinuxPackageDefinition package, LinuxFormat format, InstallerContext context)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                throw Error("IK007", "PupNet builds AppImages and Flatpaks on Linux only.");
            var extension = package.MainPackage != null;
            var pupnet = FindPupNet();
            if (format == LinuxFormat.Flatpak)
                CheckFlatpak((package.MainPackage ?? package).FlatpakRuntimeVersion);

            var work = Path.GetFullPath(Path.Combine(context.IntermediateDirectory, "pupnet", package.ResolvedPackageName, format.ToString().ToLowerInvariant()));
            if (Directory.Exists(work))
                Directory.Delete(work, true);
            Directory.CreateDirectory(work);

            var tools = Environment.GetEnvironmentVariable(AppImageToolVariable);
            var runtime = string.IsNullOrWhiteSpace(tools) ? null : Path.Combine(tools!, "runtime-x86_64");
            if (extension)
                PupNetConfig.WriteExtension(package, context, work);
            else
                PupNetConfig.Write(package, format, context, work, File.Exists(runtime) ? runtime : null);
            Run("chmod", new[] { "+x", Path.Combine(work, PupNetConfig.ScriptFile) });

            // PupNet works in a short folder of its own and reads the config through a link in it. It can't run a script whose path has
            // a space, flatpak-builder fails when the path is too long, and two builds of an app would share PupNet's default folder.
            var temp = Path.Combine(Path.GetTempPath(), "installkit-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(temp);
            try
            {
                var link = Path.Combine(temp, "config");
                Run("ln", new[] { "-s", work, link });
                var file = PupNetConfig.FileName(package, format, context);
                var arguments = pupnet.Arguments.Concat(new[]
                {
                    Path.Combine(link, PupNetConfig.ConfigFile), "--kind", format.ToString().ToLowerInvariant(), "--runtime", "linux-x64", "--output", file, "--skip-yes",
                });
                if (extension)
                    Run(Path.Combine(work, PupNetConfig.ScriptFile), new string[0], null, environment => environment["TMPDIR"] = temp);
                else Run(pupnet.Program, arguments, pupnet.Directory, environment =>
                {
                    environment["TMPDIR"] = temp;
                    environment["APPIMAGE_EXTRACT_AND_RUN"] = "1"; // appimagetool is an AppImage, and build machines often lack FUSE
                    if (!string.IsNullOrWhiteSpace(tools))
                        environment["PATH"] = tools + ":" + environment["PATH"];
                });

                var built = Path.Combine(work, "out", file);
                if (!File.Exists(built))
                    throw new InvalidOperationException($"{(extension ? "flatpak" : "PupNet")} did not write '{built}'.");
                var output = Path.Combine(context.OutputDirectory, file);
                File.Delete(output);
                File.Move(built, output);
                return output;
            }
            finally
            {
                Directory.Delete(temp, true);
            }
        }

        static (string Program, string[] Arguments, string? Directory) FindPupNet()
        {
            var custom = Environment.GetEnvironmentVariable(PathVariable);
            if (!string.IsNullOrWhiteSpace(custom))
                return File.Exists(custom) ? (Path.GetFullPath(custom), new string[0], null) : throw Error("IK420", $"{PathVariable} is '{custom}', which does not exist.");

            var root = Environment.GetEnvironmentVariable(ToolRootVariable);
            if (!string.IsNullOrWhiteSpace(root))
                return ("dotnet", new[] { "tool", "run", "pupnet", "--" }, root);

            var program = OnPath("pupnet") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools", "pupnet");
            return File.Exists(program) ? (program, new string[0], null)
                : throw Error("IK420", "PupNet, which builds AppImages and Flatpaks, is not installed. Add it to the tool manifest of your repository with 'dotnet tool install KuiperZone.PupNet', or install it for yourself with 'dotnet tool install -g KuiperZone.PupNet'.");
        }

        static void CheckFlatpak(string version)
        {
            var missing = new[] { "flatpak", "flatpak-builder" }.Where(p => OnPath(p) == null).ToList();
            if (missing.Count > 0)
                throw Error("IK421", $"Building a Flatpak needs {string.Join(" and ", missing)}. On Debian and Ubuntu: sudo apt install flatpak flatpak-builder. On Fedora: sudo dnf install flatpak flatpak-builder.");

            var needed = new[] { "org.freedesktop.Platform", "org.freedesktop.Sdk" }.Select(n => $"{n}//{version}").Where(n => !Succeeds("flatpak", "info", n)).ToList();
            if (needed.Count > 0)
                throw Error("IK422", $"Building a Flatpak needs the Freedesktop runtime {version}. Install it with: flatpak remote-add --user --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo && flatpak install --user -y flathub {string.Join(" ", needed)}");
        }

        static string? OnPath(string program) => (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(':').Where(d => d.Length > 0).Select(d => Path.Combine(d, program)).FirstOrDefault(File.Exists);

        static InstallerValidationException Error(string code, string message) => new InstallerValidationException(new[] { new ValidationError(code, message) });

        static bool Succeeds(string program, params string[] arguments) => Start(program, arguments, null, null).ExitCode == 0;

        static void Run(string program, IEnumerable<string> arguments, string? directory = null, Action<IDictionary<string, string>>? configure = null)
        {
            var (exitCode, output) = Start(program, arguments, directory, configure);
            if (exitCode != 0)
                throw new InvalidOperationException($"{Path.GetFileName(program)} failed with exit code {exitCode}: {output}");
        }

        static (int ExitCode, string Output) Start(string program, IEnumerable<string> arguments, string? directory, Action<IDictionary<string, string>>? configure)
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
