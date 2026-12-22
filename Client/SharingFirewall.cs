using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using Avalonia.Controls;

namespace Worship;

internal sealed record SharingFirewall(string Message, ProcessStartInfo? Registration = null, bool Ready = false)
{
    // Read effective policy, including centrally managed restrictions. The query is
    // constant and unprivileged. Paths and network data are never PowerShell code.
    private const string Query = """
        $ErrorActionPreference = 'Stop'
        $nic = Get-NetConnectionProfile -InterfaceIndex ([int]$env:WI_INTERFACE) | Select-Object -First 1
        $profile = switch ([int]$nic.NetworkCategory) { 0 {'Public'} 1 {'Private'} 2 {'Domain'} }
        if (!$nic -or !$profile) { exit 1 }
        $profile
        $policy = Get-NetFirewallProfile -PolicyStore ActiveStore -Name $profile
        if ($policy.Enabled -eq 'False') { 'Ready'; exit }
        if ($policy.AllowInboundRules -eq 'False') { 'Managed'; exit }
        $rules = Get-NetFirewallApplicationFilter -PolicyStore ActiveStore -Program $env:WI_APP -ErrorAction SilentlyContinue |
            Get-NetFirewallRule -PolicyStore ActiveStore |
            Where-Object { $_.Enabled -eq 'True' -and $_.Direction -eq 'Inbound' -and
                ($_.Profile -eq 'Any' -or ($_.Profile.ToString() -split ', ') -contains $profile) }
        $allowed = $false
        foreach ($rule in $rules) {
            $filter = $rule | Get-NetFirewallPortFilter
            if ($filter.Protocol -notin 'TCP','Any','6') { continue }
            if ($rule.Action -eq 'Block') { 'Blocked'; exit }
            if ($rule.Action -ne 'Allow' -or $filter.LocalPort -ne 'Any') { continue }
            $remote = ($rule | Get-NetFirewallAddressFilter).RemoteAddress
            if ($remote -contains 'Any' -or $remote -contains 'LocalSubnet' -or
                $remote -contains 'LocalSubnet4' -or $remote -contains $env:WI_SUBNET -or
                $remote -contains $env:WI_MASKED) { $allowed = $true }
        }
        if ($allowed -or $policy.DefaultInboundAction -eq 'Allow') { 'Ready' }
        elseif ($policy.AllowLocalFirewallRules -eq 'False') { 'Managed' }
        else { 'Missing' }
        """;

    public static async Task<SharingFirewall> Inspect(string? app=null)
    {
        const string unknown="Windows Firewall could not be checked. Check the allowed apps for this copy of Worship Inc.";
        app??=Environment.ProcessPath;
        if (!OperatingSystem.IsWindows() || app==null ||
            !Path.GetFileName(app).Equals("WorshipInc.exe",StringComparison.OrdinalIgnoreCase))
            return new("Run WorshipInc.exe to set up local publishing.");
        var lan=LanAddress.Current().FirstOrDefault();
        if (lan==null) return new("Connect to Wi-Fi or Ethernet before setting up publishing.");
        var mask=uint.MaxValue << (32-lan.Prefix);
        var network=BinaryPrimitives.ReadUInt32BigEndian(lan.Address.GetAddressBytes()) & mask;
        static IPAddress IP(uint bits)
        {
            Span<byte> bytes=stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes,bits);
            return new IPAddress(bytes);
        }
        var subnet=$"{IP(network)}/{lan.Prefix}";
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true,
            ArgumentList={"-NoLogo","-NoProfile","-NonInteractive","-Command",Query}
        };
        start.Environment["WI_APP"]=app;
        start.Environment["WI_INTERFACE"]=lan.InterfaceIndex.ToString();
        start.Environment["WI_SUBNET"]=subnet;
        start.Environment["WI_MASKED"]=$"{IP(network)}/{IP(mask)}";
        try
        {
            using var process=Process.Start(start)!;
            var output=process.StandardOutput.ReadToEndAsync();
            var errors=process.StandardError.ReadToEndAsync();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { process.Kill(); return new(unknown); }
            await errors;
            var lines=(await output).Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            return process.ExitCode==0 && lines is [var profile,var state]
                ? Evaluate(app,subnet,profile,state) : new(unknown);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return new(unknown);
        }
    }

    internal static SharingFirewall Evaluate(string app,string subnet,string profile,string state)
    {
        var scope=$"{profile} network {subnet}";
        if (state=="Ready") return new($"No additional Windows Firewall rule is needed for the {scope}.",Ready:true);
        if (state=="Managed") return new($"Windows policy restricts inbound rules on the {scope}. Ask your administrator to allow Worship Inc for local publishing. You can still join another publisher.");
        if (state=="Blocked") return new($"Windows Firewall has a blocking rule for this copy of Worship Inc on the {scope}. Review it in Windows Security before publishing.");
        if (state!="Missing" || profile is not ("Domain" or "Private" or "Public"))
            return new("Unable to verify Windows Firewall. Check the allowed apps in Windows Security.");
        var command=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"netsh.exe"))
        {
            UseShellExecute=true, Verb="runas", WindowStyle=ProcessWindowStyle.Hidden,
            ArgumentList={"advfirewall","firewall","add","rule",$"name=Worship Inc - local publishing ({profile} {subnet})",
                "dir=in","action=allow","enable=yes","protocol=TCP",$"program={app}",$"profile={profile}",$"remoteip={subnet}"}
        };
        return new($"Allow devices on the {scope} to request a connection to this copy of Worship Inc? Only allow this on a trusted network. The TCP rule also applies on other {profile} networks using that subnet. Windows will ask for administrator approval. You can join without this rule.",command);
    }
}

public sealed partial class Stage
{
    private SharingFirewall? firewall;

    internal async Task CheckFirewall(bool startup=false)
    {
        var previous=modal.Child;
        firewall=await SharingFirewall.Inspect();
        if (disposed || modal.Child!=previous || denyJoin!=null) return;
        if (startup && (firewall.Registration==null || Online || modal.IsVisible)) return;
        var panel=new StackPanel { Spacing=14, Children={ Explanation(firewall.Message) } };
        if (firewall.Registration is {} command)
        {
            panel.Children.Add(Explanation(Environment.ProcessPath!));
            panel.Children.Add(TaskButton(UiStrings.AllowLocalPublishing,async ()=>
            {
                var original=modal.Child;
                try
                {
                    using var process=Process.Start(command) ?? throw new IOException("Could not start Windows Firewall setup.");
                    await process.WaitForExitAsync();
                    if (process.ExitCode!=0) throw new IOException("Windows did not add the rule. Check your administrator permissions.");
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode==1223)
                {
                    throw new IOException("Administrator approval was cancelled. No rule was added.");
                }
                if (original==modal.Child && !disposed) await CheckFirewall();
            }));
            panel.Children.Add(Btn(UiStrings.NotNow,CloseDialog,light:true));
        }
        Dialog("Windows Firewall",panel,maxWidth:510);
    }
}
