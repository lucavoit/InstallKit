#!/usr/bin/env bash
# Builds a signed .pkg the way a user on a Mac would: a project outside this repository that uses only the packed NuGet packages. The
# certificates are made here and trusted by nobody else, so this checks everything about signing except what Apple decides.
# It changes the keychains of the machine, so run it only on a disposable one.
#
#   qa/macos/build-consumer.sh artifacts/packages /tmp/consumer
set -euo pipefail
packages=$(cd "$1" && pwd)
work=$2
[ ! -e "$work" ] || { echo "$work already exists" >&2; exit 1; }
mkdir -p "$work/App" "$work/App.Installer"
work=$(cd "$work" && pwd)
fail() { echo "FAILED: $*" >&2; exit 1; }

sdk=$(basename "$(ls "$packages"/InstallKit.Sdk.*.nupkg | head -1)" .nupkg)
version=${sdk#InstallKit.Sdk.}

keychain=$work/test.keychain-db
security create-keychain -p test "$keychain"
security set-keychain-settings "$keychain"
security unlock-keychain -p test "$keychain"
security list-keychains -d user -s "$keychain" $(security list-keychains -d user | tr -d '"')
# name, extended key usage: 1.2.840.113635.100.4.13 is that of an installer certificate of Apple.
certificate() {
  printf '[req]\ndistinguished_name=dn\nx509_extensions=ext\nprompt=no\n[dn]\nCN=%s\n[ext]\nbasicConstraints=critical,CA:false\nkeyUsage=critical,digitalSignature\nextendedKeyUsage=critical,%s\n' "$1" "$2" > "$work/$3.cnf"
  /usr/bin/openssl req -x509 -newkey rsa:2048 -nodes -days 2 -config "$work/$3.cnf" -keyout "$work/$3.key" -out "$work/$3.pem" 2>/dev/null
  /usr/bin/openssl pkcs12 -export -inkey "$work/$3.key" -in "$work/$3.pem" -out "$work/$3.p12" -passout pass:test
  security import "$work/$3.p12" -k "$keychain" -P test -T /usr/bin/codesign -T /usr/bin/productbuild -T /usr/bin/productsign
  sudo security add-trusted-cert -d -r trustRoot -k /Library/Keychains/System.keychain "$work/$3.pem"
}
certificate "InstallKit Test App" codeSigning app
certificate "InstallKit Test Installer" 1.2.840.113635.100.4.13 installer
security set-key-partition-list -S apple-tool:,apple:,codesign: -s -k test "$keychain" >/dev/null
security find-identity "$keychain"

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
  <PropertyGroup>
    <InstallKitEngine>PkgBuild</InstallKitEngine>
    <InstallKitMacRuntimes>osx-arm64</InstallKitMacRuntimes>
  </PropertyGroup>
  <ItemGroup><InstallerPayload Include="../App/App.csproj" /></ItemGroup>
</Project>
XML
# The default entitlements, and one that a certificate without an Apple team needs to load the libraries of .NET.
cat > "$work/App.Installer/test.entitlements" <<'XML'
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
  <key>com.apple.security.cs.allow-jit</key><true/>
  <key>com.apple.security.cs.disable-library-validation</key><true/>
</dict></plist>
XML
cat > "$work/App.Installer/Program.cs" <<'CS'
using InstallKit;

return InstallerHost.Run(args, plan => plan.App(AppBuilder.Create("Consumer Demo")
    .WithAppId("com.contoso.ConsumerDemo")
    .WithMainExecutable("App")
    .Content(c => c.Payload("App"))
    .Mac(m => m.WithEntitlementsFile("test.entitlements"))));
CS

cd "$work"
dotnet build App.Installer -c Release -p:Version=1.2.3 -p:InstallKitBuildOnBuild=true \
  "-p:InstallKitMacAppIdentity=InstallKit Test App" "-p:InstallKitMacInstallerIdentity=InstallKit Test Installer"
pkg=App.Installer/bin/installer/Release/consumer-demo-1.2.3-arm64.pkg
pkgutil --check-signature "$pkg" | tee signature.txt || true
grep -q "InstallKit Test Installer" signature.txt || fail "the .pkg is not signed"
sudo installer -allowUntrusted -pkg "$pkg" -target /
app="/Applications/Consumer Demo.app"
codesign --verify --deep --strict --verbose=2 "$app"
details=$(codesign -dvv "$app" 2>&1)
echo "$details"
[[ "$details" == *"(runtime)"* && "$details" == *"Authority=InstallKit Test App"* && "$details" == *"Timestamp="* ]] || fail "the app is not signed as notarization requires"
[ "$("$app/Contents/MacOS/App")" = "Hello from the package." ] || fail "the signed app does not run"
sudo rm -rf "$app"
echo "OK"
