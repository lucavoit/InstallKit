using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace InstallKit.WixSharp.Engine.Tests;

/// <summary>What the engine writes for an MSI. Every test below guards something that broke in a real build at some point.</summary>
public class MsiEngineTests
{
    static string? A(XElement element, string name) => (string?)element.Attribute(name);

    [Fact]
    public void The_install_directory_has_its_id_and_sits_under_the_manufacturer_in_program_files()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App().WithMainExecutable("App.exe"));

        var installDir = wxs.One("Directory", "INSTALLDIR");
        Assert.Equal("My App", A(installDir, "Name"));
        Assert.Equal("Contoso", A(installDir.Parent!, "Name"));
        Assert.Equal("ProgramFiles64Folder", A(installDir.Parent!.Parent!, "Id"));
        Assert.Contains(installDir.Descendants().Where(e => e.Name.LocalName == "File"), f => (A(f, "Source") ?? "").EndsWith("App.exe"));
    }

    [Fact]
    public void Registry_values_are_top_level_and_keep_their_types()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App()
            .Machine(m => m
                .Registry(RegistryHive.LocalMachine, @"Software\Contoso\App", "InstallPath", "[INSTALLDIR]")
                .Registry(RegistryHive.LocalMachine, @"Software\Contoso\App", null, "default")
                .Registry(RegistryHive.CurrentUser, @"Software\Contoso\App", "Logs", @"%LOCALAPPDATA%\Logs", RegistryValueKind.ExpandString)
                .Registry(RegistryHive.LocalMachine, @"Software\Contoso\App", "Telemetry", 0)));

        // WixSharp rejects registry values inside a directory, so they are components of their own.
        Assert.DoesNotContain(wxs.One("Directory", "INSTALLDIR").Descendants(), e => e.Name.LocalName == "RegistryKey");

        var values = wxs.All("RegistryValue").ToDictionary(v => A(v, "Id")!);
        Assert.Equal("string", A(values["InstallKitReg1"], "Type"));
        Assert.Null(A(values["InstallKitReg2"], "Name"));            // the default value has no name
        Assert.Equal("expandable", A(values["InstallKitReg3"], "Type"));
        Assert.Equal("integer", A(values["InstallKitReg4"], "Type"));
        Assert.Equal("0", A(values["InstallKitReg4"], "Value"));
    }

    [Fact]
    public void A_percent_in_a_string_value_does_not_turn_it_into_an_expandable_value()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App().WithMainExecutable("App.exe").Shell(s => s.FileAssociation(".foo", "Foo document").UrlProtocol("myapp", "My App link")));

        var commands = wxs.All("RegistryValue").Where(v => (A(v, "Value") ?? "").Contains("%1")).ToList();
        Assert.Equal(2, commands.Count);
        Assert.All(commands, v => Assert.Equal("string", A(v, "Type")));
        Assert.Contains(wxs.All("RegistryValue"), v => A(v, "Name") == "URL Protocol" && A(v, "Value") == "");
        Assert.Contains(wxs.All("RegistryKey"), k => A(k, "Root") == "HKCR" && A(k, "Key") == ".foo");
    }

    [Fact]
    public void Environment_variables_add_to_path_at_the_end_or_the_start()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App().Machine(m => m.PathEntry("[INSTALLDIR]bin").PathEntry("[INSTALLDIR]tools", prepend: true).EnvironmentVariable("APP_HOME", "[INSTALLDIR]")));

        var variables = wxs.All("Environment").ToDictionary(e => A(e, "Id")!);
        Assert.Equal(("PATH", "last", "set"), (A(variables["InstallKitEnv1"], "Name"), A(variables["InstallKitEnv1"], "Part"), A(variables["InstallKitEnv1"], "Action")));
        Assert.Equal("first", A(variables["InstallKitEnv2"], "Part"));
        Assert.Equal("all", A(variables["InstallKitEnv3"], "Part"));
        Assert.All(variables.Values, e => Assert.Equal("yes", A(e, "System")));
        Assert.All(variables.Values, e => Assert.NotEqual("yes", A(e, "Permanent")));
    }

    [Fact]
    public void A_per_user_install_writes_user_environment_variables()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App().WithScope(InstallScope.PerUser).Machine(m => m.EnvironmentVariable("APP_HOME", "x")));

        Assert.Equal("no", A(wxs.One("Environment"), "System"));
    }

    [Fact]
    public void Firewall_exceptions_are_enabled_and_carry_their_port_program_and_scope()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App()
            .Machine(m => m
                .FirewallRule("Web", "8080")
                .FirewallRule("Service", executable: "Svc.exe", scope: FirewallScope.LocalSubnet, profile: FirewallProfile.Private)));

        var rules = wxs.All("FirewallException").ToDictionary(r => A(r, "Name")!);
        // WixSharp leaves an exception disabled unless it is asked to enable it.
        Assert.All(rules.Values, r => Assert.Equal("yes", A(r, "Enabled")));
        Assert.Equal(("8080", "tcp", "any"), (A(rules["Web"], "Port"), A(rules["Web"], "Protocol"), A(rules["Web"], "Scope")));
        Assert.Equal("[INSTALLDIR]Svc.exe", A(rules["Service"], "Program"));
        Assert.Equal(("localSubnet", "private"), (A(rules["Service"], "Scope"), A(rules["Service"], "Profile")));
    }

    [Fact]
    public void Folder_permissions_land_on_the_install_folder_and_never_on_program_files()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App()
            .Machine(m => m
                .FolderPermission("Authenticated Users", FolderRights.Modify)
                .FolderPermission("Users", FolderRights.Modify, "logs")
                .FolderPermission(@"NT AUTHORITY\LocalService", FolderRights.Read, "bin")));

        var installDir = wxs.One("Directory", "INSTALLDIR");
        var inside = installDir.Descendants().Where(e => e.Name.LocalName == "PermissionEx").ToList();
        Assert.Equal(3, inside.Count);
        Assert.Equal(inside.Count, wxs.All("PermissionEx").Count());      // none anywhere else, in particular not on Program Files

        var modify = inside.Single(p => A(p, "User") == "Authenticated Users");
        Assert.Equal(new[] { "yes", "yes", "yes", "yes" }, new[] { A(modify, "GenericRead"), A(modify, "GenericWrite"), A(modify, "GenericExecute"), A(modify, "Delete") });
        Assert.Null(A(modify, "GenericAll"));
        Assert.Null(A(modify, "DeleteChild"));                           // Windows' "Modify" does not include it

        var service = inside.Single(p => A(p, "User") == "LocalService");
        Assert.Equal("NT AUTHORITY", A(service, "Domain"));
        Assert.Null(A(service, "GenericWrite"));

        // A folder with no files of the product is created, with its permission on it.
        var logs = installDir.Descendants().Single(e => e.Name.LocalName == "Directory" && A(e, "Name") == "logs");
        Assert.Equal("Users", A(logs.Descendants().Single(e => e.Name.LocalName == "PermissionEx"), "User"));
    }

    [Fact]
    public void Without_folder_permissions_there_is_no_permission_component_at_all()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App());

        Assert.Empty(wxs.All("PermissionEx"));
        Assert.Equal("INSTALLDIR", A(wxs.One("Directory", "INSTALLDIR"), "Id"));
    }

    [Fact]
    public void An_xml_value_edits_the_installed_file_with_escaped_brackets_in_the_xpath()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App().Machine(m => m.XmlValue("app.config", "/configuration/appSettings/add[@key='Server']/@value", "[SERVER]")));

        var edit = wxs.One("XmlFile");
        Assert.Equal("setValue", A(edit, "Action"));
        Assert.Equal("/configuration/appSettings/add[\\[]@key='Server'[\\]]/@value", A(edit, "ElementPath"));
        Assert.Equal("[SERVER]", A(edit, "Value"));

        // It is a child of the component that holds the file, and refers to that file.
        var file = edit.Parent!.Elements().Single(e => e.Name.LocalName == "File");
        Assert.EndsWith("app.config", A(file, "Source"));
        Assert.Equal($"[#{A(file, "Id")}]", A(edit, "File"));
    }

    [Fact]
    public void Closing_a_program_asks_and_can_end_it()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App().Lifecycle(l => l.CloseApplication("App.exe", terminate: true, timeoutSeconds: 10).CloseApplication("Other.exe")));

        var rules = wxs.All("CloseApplication").ToDictionary(r => A(r, "Target")!);
        Assert.Equal(("0", "10"), (A(rules["App.exe"], "TerminateProcess"), A(rules["App.exe"], "Timeout")));
        Assert.Null(A(rules["Other.exe"], "TerminateProcess"));
        Assert.All(rules.Values, r => Assert.Equal("yes", A(r, "CloseMessage")));
    }

    [Fact]
    public void Optional_features_hold_their_files_and_the_rest_stays_in_complete()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App()
            .Feature("Documentation", "Help files", f => f.Directory(workspace.Docs, "docs"))
            .Feature("Samples", f => f.Directory(workspace.Docs, "samples"), installedByDefault: false));

        var features = wxs.All("Feature").ToDictionary(f => A(f, "Id")!);
        // WixSharp numbers the default feature when it has built several projects in one process ("Complete.1").
        var complete = features.Keys.Single(k => k.StartsWith("Complete"));
        Assert.Equal(new[] { "Documentation", "Samples" }, features.Keys.Where(k => k != complete).OrderBy(k => k));
        Assert.Equal(("Documentation", "1", "Help files"), (A(features["Documentation"], "Title"), A(features["Documentation"], "Level"), A(features["Documentation"], "Description")));
        Assert.Equal("2", A(features["Samples"], "Level"));                  // off by default

        System.Collections.Generic.List<string> FilesOf(string feature) =>
            features[feature].Elements().Where(e => e.Name.LocalName == "ComponentRef")
                .SelectMany(r => wxs.All("Component").Where(c => A(c, "Id") == A(r, "Id")))
                .SelectMany(c => c.Elements().Where(e => e.Name.LocalName == "File")).Select(f => A(f, "Source")!).ToList();

        Assert.Contains(FilesOf("Documentation"), f => f.EndsWith("readme.txt"));
        Assert.Contains(FilesOf("Samples"), f => f.EndsWith("readme.txt"));
        Assert.Contains(FilesOf(complete), f => f.EndsWith("App.exe"));
        Assert.DoesNotContain(FilesOf(complete), f => f.EndsWith("readme.txt"));
    }

    [Fact]
    public void A_prompted_property_is_secure_and_a_missing_default_leaves_out_the_value()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App().Settings(s => s.Prompt("SERVER", "Server", "localhost").Prompt("NOTES", "Notes").Property("MODE", "client")));

        var properties = wxs.All("Property").Where(p => new[] { "SERVER", "NOTES", "MODE" }.Contains(A(p, "Id"))).ToDictionary(p => A(p, "Id")!);
        Assert.Equal(("localhost", "yes"), (A(properties["SERVER"], "Value"), A(properties["SERVER"], "Secure")));
        Assert.Equal("yes", A(properties["NOTES"], "Secure"));
        Assert.Null(A(properties["NOTES"], "Value"));                        // WiX rejects an empty Value
        Assert.Null(A(properties["MODE"], "Secure"));
    }

    [Fact]
    public void A_service_is_installed_next_to_its_executable_and_stopped_and_removed_with_it()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App().Machine(m => m.Service("Svc.exe", "MySvc", s => s.WithDisplayName("My Service"))));

        var component = wxs.One("ServiceInstall").Parent!;
        Assert.EndsWith("Svc.exe", A(component.Elements().Single(e => e.Name.LocalName == "File"), "Source"));
        Assert.Equal(("MySvc", "My Service", "auto"), (A(wxs.One("ServiceInstall"), "Name"), A(wxs.One("ServiceInstall"), "DisplayName"), A(wxs.One("ServiceInstall"), "Start")));
        Assert.Equal(3, component.Elements().Count(e => e.Name.LocalName == "ServiceControl"));
    }

    [Fact]
    public void A_side_by_side_product_has_the_name_code_folder_and_service_of_its_line()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App().WithSideBySide(SideBySideMode.MajorMinor).Machine(m => m.Service("Svc.exe", "MySvc")));

        var package = wxs.One("Package");
        Assert.Equal("My App 3.1", A(package, "Name"));
        Assert.Equal(SideBySide.DeriveUpgradeCode(System.Guid.Parse(Wxs.Code), "3.1"), System.Guid.Parse(A(package, "UpgradeCode")!));
        Assert.Equal("My App 3.1", A(wxs.One("Directory", "INSTALLDIR"), "Name"));
        Assert.Equal("MySvc-3.1", A(wxs.One("ServiceInstall"), "Name"));
    }

    [Fact]
    public void A_per_user_install_has_the_per_user_scope()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App().WithScope(InstallScope.PerUser));

        Assert.Equal("perUser", A(wxs.One("Package"), "Scope"));
    }

    [Fact]
    public void Files_with_long_names_get_identifiers_within_the_72_character_limit_and_every_reference_resolves()
    {
        var workspace = new Wxs.Workspace();
        var longName = "Microsoft.Extensions.Configuration.EnvironmentVariables.Extra.Long.Name.dll";
        System.IO.File.WriteAllText(System.IO.Path.Combine(workspace.Payload, longName), "x");
        var longConfig = "A.Very.Long.Application.Configuration.File.Name.For.Testing.Limits.config";
        System.IO.File.WriteAllText(System.IO.Path.Combine(workspace.Payload, longConfig), "<configuration/>");

        var wxs = Wxs.Msi(workspace, workspace.App().Machine(m => m.XmlValue(longConfig, "/configuration/@x", "1")));

        Assert.All(wxs.All("Component").Concat(wxs.All("File")), e => Assert.True(A(e, "Id")!.Length <= 72, A(e, "Id")));

        var components = wxs.All("Component").Select(c => A(c, "Id")).ToHashSet();
        Assert.All(wxs.All("ComponentRef"), r => Assert.Contains(A(r, "Id"), components));

        // The XML edit still points at the file it edits, whose id was shortened too.
        var edit = wxs.One("XmlFile");
        var file = edit.Parent!.Elements().Single(e => e.Name.LocalName == "File");
        Assert.EndsWith(longConfig, A(file, "Source"));
        Assert.Equal($"[#{A(file, "Id")}]", A(edit, "File"));
    }

    [Fact]
    public void A_service_in_a_subfolder_of_the_install_directory_is_installed_there()
    {
        var workspace = new Wxs.Workspace();
        var tools = System.IO.Path.Combine(workspace.Root, "tools");
        System.IO.Directory.CreateDirectory(tools);
        System.IO.File.WriteAllText(System.IO.Path.Combine(tools, "Tool.exe"), "x");
        System.IO.File.WriteAllText(System.IO.Path.Combine(tools, "other.txt"), "x");

        var wxs = Wxs.Msi(workspace, workspace.App().Content(c => c.Directory(tools, "tools")).Machine(m => m.Service(@"tools\Tool.exe", "ToolSvc")));

        var folder = wxs.One("Directory", "INSTALLDIR").Elements().Single(e => e.Name.LocalName == "Directory" && A(e, "Name") == "tools");
        var component = wxs.One("ServiceInstall").Parent!;
        Assert.Same(folder, component.Parent);
        Assert.EndsWith("Tool.exe", A(component.Elements().Single(e => e.Name.LocalName == "File"), "Source"));
        // The other file of the folder is still installed, once.
        Assert.Single(folder.Descendants(), e => e.Name.LocalName == "File" && (A(e, "Source") ?? "").EndsWith("other.txt"));
    }

    // The modern UI generates its dialog images with GDI+, so this one only runs on Windows (as does CI).
    [Fact]
    public void The_modern_welcome_page_of_a_product_with_features_leads_to_the_feature_page()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App()
            .Feature("Tray", "Notification agent", f => f.Directory(workspace.Docs, "agent"))
            .Appearance(a => a.Modern()));

        // Our dialog set replaced WixUI_Minimal, whose single Install page is what a missing feature page looks like.
        var uiRefs = wxs.All("UIRef").Select(r => A(r, "Id")).ToList();
        Assert.Contains("InstallKit_Modern", uiRefs);
        Assert.DoesNotContain("WixUI_Minimal", uiRefs);
        // WixSharp writes the stock set as a WixUI element (WiX 4 and later); left in place it would be linked and ours dropped.
        Assert.DoesNotContain(wxs.All("WixUI"), e => A(e, "Id") == "WixUI_Minimal");
        Assert.Contains(wxs.All("Feature"), f => A(f, "Id") == "Tray");

        var welcome = wxs.One("Dialog", "InstallKit_WelcomeDlg");
        var button = welcome.Elements().Single(e => e.Name.LocalName == "Control" && A(e, "Id") == "Install");
        Assert.Equal("Next", A(button, "Text"));
        Assert.Contains(button.Elements(), p => p.Name.LocalName == "Publish" && A(p, "Event") == "NewDialog" && A(p, "Value") == "CustomizeDlg");
        Assert.DoesNotContain(button.Elements(), p => p.Name.LocalName == "Publish" && A(p, "Event") == "EndDialog");

        Assert.Contains(wxs.All("Show"), s => A(s, "Dialog") == "InstallKit_WelcomeDlg" && A(s, "Condition") == "NOT Installed");
        Assert.Contains(wxs.All("DialogRef"), d => A(d, "Id") == "CustomizeDlg");
    }

    [Fact]
    public void A_service_and_an_xml_edit_in_a_feature_belong_to_that_feature_and_not_to_the_core()
    {
        var workspace = new Wxs.Workspace();
        var worker = System.IO.Path.Combine(workspace.Root, "worker");
        System.IO.Directory.CreateDirectory(worker);
        System.IO.File.WriteAllText(System.IO.Path.Combine(worker, "Worker.exe"), "x");
        System.IO.File.WriteAllText(System.IO.Path.Combine(worker, "worker.config"), "<configuration/>");

        var wxs = Wxs.Msi(workspace, workspace.App()
            .Feature("Worker", f => f.Directory(worker, "worker"), installedByDefault: false)
            .Machine(m => m
                .Service(@"worker\Worker.exe", "WorkerSvc")
                .XmlValue(@"worker\worker.config", "/configuration/@x", "1")));

        var feature = wxs.All("Feature").Single(f => A(f, "Id") == "Worker");
        var refs = feature.Elements().Where(e => e.Name.LocalName == "ComponentRef").Select(r => A(r, "Id")).ToHashSet();

        // The service's and the XML edit's components are in the feature (which is off by default) ...
        Assert.Contains(A(wxs.One("ServiceInstall").Parent!, "Id"), refs);
        Assert.Contains(A(wxs.One("XmlFile").Parent!, "Id"), refs);

        // ... and in no other feature, in particular not in the always-installed one.
        var elsewhere = wxs.All("Feature").Where(f => A(f, "Id") != "Worker")
            .SelectMany(f => f.Elements().Where(e => e.Name.LocalName == "ComponentRef")).Select(r => A(r, "Id")).ToHashSet();
        Assert.DoesNotContain(A(wxs.One("ServiceInstall").Parent!, "Id"), elsewhere);
        Assert.DoesNotContain(A(wxs.One("XmlFile").Parent!, "Id"), elsewhere);
    }

    [Fact]
    public void Launch_conditions_are_written_with_their_messages()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App().Appearance(a => a.Classic(InstallerUi.Minimal))
            .Requirements(r => r.Requires64Bit().RequiresWindows(19041).LaunchCondition("MYPROP = 1", "Set MYPROP.")));

        var launches = wxs.All("Launch").ToList();
        Assert.Contains(launches, l => A(l, "Condition") == "Installed OR (VersionNT64)");
        Assert.Contains(launches, l => A(l, "Condition") == "Installed OR (INSTALLKIT_WINDOWS_BUILD >= 19041)");
        Assert.Contains(wxs.All("RegistrySearch"), r => A(r, "Name") == "CurrentBuildNumber");
        Assert.Contains(launches, l => A(l, "Condition") == "MYPROP = 1" && A(l, "Message") == "Set MYPROP.");
        // The classic UI needs no .NET Framework, so nothing is added on its own.
        Assert.DoesNotContain(launches, l => (A(l, "Condition") ?? "").Contains("INSTALLKIT_NETFX_RELEASE"));
    }

    [Fact]
    public void The_dotnet_framework_48_condition_checks_the_release_value_and_explains_what_to_do()
    {
        var workspace = new Wxs.Workspace();
        var plan = new InstallerPlan(workspace.Context);
        var msi = plan.Msi(workspace.App().Appearance(a => a.Classic(InstallerUi.Minimal)));
        var project = WixSharpEngine.CreateMsiProject(msi, workspace.Context);

        // The engine adds this itself for the flat/WPF dialogs and managed install events (not compiled into this test build).
        WixSharpEngine.AddNetFrameworkCondition(project, msi);
        var wxs = System.Xml.Linq.XDocument.Load(project.BuildWxs(global::WixSharp.Compiler.OutputType.MSI, System.IO.Path.Combine(workspace.Root, "netfx.wxs")));

        var launch = wxs.All("Launch").Single(l => (A(l, "Condition") ?? "").Contains("INSTALLKIT_NETFX_RELEASE"));
        Assert.Equal("Installed OR (INSTALLKIT_NETFX_RELEASE >= \"#528040\")", A(launch, "Condition"));
        Assert.Contains(".NET Framework 4.8", A(launch, "Message"));
        var search = wxs.All("RegistrySearch").Single(r => A(r, "Key")!.EndsWith(@"NDP\v4\Full"));
        Assert.Equal("Release", A(search, "Name"));
    }

    [Fact]
    public void A_data_folder_is_created_below_program_data_with_its_access()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App().Appearance(a => a.Classic(InstallerUi.Minimal))
            .Machine(m => m.DataFolder(System.Environment.SpecialFolder.CommonApplicationData, @"Contoso\My App", f => f
                .Allow("SYSTEM", FolderRights.FullControl)
                .Allow("Administrators", FolderRights.FullControl)
                .Allow("Users", FolderRights.Read))));

        var root = wxs.All("StandardDirectory").Single(d => A(d, "Id") == "CommonAppDataFolder");
        var vendor = root.Elements().Single(d => A(d, "Name") == "Contoso");
        var leaf = vendor.Elements().Single(d => A(d, "Name") == "My App");
        var permissions = leaf.Descendants().Where(e => e.Name.LocalName == "PermissionEx").ToList();
        Assert.Equal(new[] { "SYSTEM", "Administrators", "Users" }, permissions.Select(p => A(p, "User")));
        Assert.Equal("yes", A(permissions[0], "GenericAll"));
        Assert.Equal(("yes", "yes", null), (A(permissions[2], "GenericRead"), A(permissions[2], "GenericExecute"), A(permissions[2], "GenericAll")));
    }

    [Fact]
    public void The_requirement_helpers_search_the_registry_once_and_add_their_conditions()
    {
        var workspace = new Wxs.Workspace();

        var wxs = Wxs.Msi(workspace, workspace.App().Appearance(a => a.Classic(InstallerUi.Minimal))
            .Requirements(r => r.RequiresNetFramework(NetFrameworkVersion.NetFx472).RequiresNetFramework(NetFrameworkVersion.NetFx48).RequiresWebView2()));

        var searches = wxs.All("RegistrySearch").ToList();
        Assert.Equal(1, searches.Count(s => A(s, "Name") == "Release"));
        var machine = searches.Single(s => A(s, "Root") == "HKLM" && A(s, "Name") == "pv");
        Assert.Contains("F3017226-FE2A-4295-8BDF-00C3A9A7E4C5", A(machine, "Key"));
        Assert.Contains(searches, s => A(s, "Root") == "HKCU" && A(s, "Name") == "pv");

        var conditions = wxs.All("Launch").Select(l => A(l, "Condition")!).ToList();
        Assert.Contains(conditions, c => c.Contains("#461808"));
        Assert.Contains(conditions, c => c.Contains("#528040"));
        Assert.Contains(conditions, c => c.Contains("INSTALLKIT_WEBVIEW2 <>"));
    }
}
