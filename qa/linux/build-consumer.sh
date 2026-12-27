#!/usr/bin/env bash
# Builds a .deb, .rpm and AppImage the way a user on Linux would: a project outside this repository that uses only the packed
# NuGet packages. The Linux counterpart of qa/consumer/Build-Consumer.ps1.
#
#   qa/linux/build-consumer.sh artifacts/packages /tmp/consumer
set -euo pipefail
packages=$(realpath "$1")
work=$2
[ ! -e "$work" ] || { echo "$work already exists" >&2; exit 1; }
mkdir -p "$work/App" "$work/App.Installer"
work=$(realpath "$work")

sdk=$(basename "$(ls "$packages"/InstallKit.Sdk.*.nupkg | head -1)" .nupkg)
version=${sdk#InstallKit.Sdk.}

cat > "$work/nuget.config" <<XML
<configuration>
  <config><add key="globalPackagesFolder" value="$work/.nuget" /></config>
  <packageSources>
    <clear />
    <add key="installkit-local" value="$packages" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
XML
cat > "$work/App/App.csproj" <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup>
</Project>
XML
echo 'System.Console.WriteLine("Hello from the package.");' > "$work/App/Program.cs"
cat > "$work/App.Installer/App.Installer.csproj" <<XML
<Project Sdk="InstallKit.Sdk/$version">
  <PropertyGroup><InstallKitEngine>Nfpm;PupNet</InstallKitEngine></PropertyGroup>
  <ItemGroup><InstallerPayload Include="../App/App.csproj" /></ItemGroup>
</Project>
XML
cat > "$work/App.Installer/Program.cs" <<'CS'
using InstallKit;

return InstallerHost.Run(args, plan => plan.App(AppBuilder.Create("Consumer Demo")
    .WithPublisher("Contoso", "support@contoso.com")
    .WithMainExecutable("App")
    .WithMenuShortcut(false)
    .Content(c => c.Payload("App"))));
CS

cd "$work"
dotnet new tool-manifest
dotnet tool install KuiperZone.PupNet --version 1.10.0
dotnet build App.Installer -c Release -p:Version=1.2.3 -p:InstallKitBuildOnBuild=true
out=App.Installer/bin/installer/Release
test -f "$out/consumer-demo-1.2.3-1.x86_64.rpm"
sudo=$([ "$(id -u)" = 0 ] || echo sudo)
$sudo apt-get install -y "./$out/consumer-demo_1.2.3_amd64.deb"
[ "$(consumer-demo)" = "Hello from the package." ]
$sudo apt-get remove -y consumer-demo
[ "$(APPIMAGE_EXTRACT_AND_RUN=1 "$out/consumer-demo-1.2.3-x86_64.AppImage")" = "Hello from the package." ]
[ ! -e "$out"/*.flatpak ] # needs an app ID

# The project template with --crossPlatform, as a user would run it.
dotnet new install "$(ls "$packages"/InstallKit.Templates.*.nupkg | head -1)" >/dev/null
dotnet new installkit -n Template.Installer --crossPlatform --bundle --product "Template Demo" --manufacturer Contoso \
  --appId com.contoso.TemplateDemo --email support@contoso.com --payload ../App/App.csproj
dotnet build Template.Installer -c Release -p:Version=1.2.3 -p:InstallKitBuildOnBuild=true -p:InstallKitEngine=Nfpm
$sudo apt-get install -y ./Template.Installer/bin/installer/Release/template-demo_1.2.3_amd64.deb
[ "$(template-demo)" = "Hello from the package." ]
$sudo apt-get remove -y template-demo
dotnet new uninstall InstallKit.Templates >/dev/null
echo "OK"
