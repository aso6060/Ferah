using System.Diagnostics;
using System.IO;
using System.Text;

namespace Ferah;

public static class RestorePoint
{
    public const int ProtectionOff = 3;

    const string Create = """
        $ErrorActionPreference='Stop'
        $key='HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore'; $name='SystemRestorePointCreationFrequency'
        function Last { [long](@(Get-CimInstance -Namespace root/default -ClassName SystemRestore -ErrorAction SilentlyContinue) | Measure-Object SequenceNumber -Maximum).Maximum }
        $code=1
        $old=(Get-ItemProperty $key -ErrorAction SilentlyContinue).$name
        try {
          $before=Last
          Set-ItemProperty $key $name 0 -Type DWord
          $r=(Invoke-CimMethod -Namespace root/default -ClassName SystemRestore -MethodName CreateRestorePoint -Arguments @{Description='Ferah';RestorePointType=[uint32]12;EventType=[uint32]100}).ReturnValue
          if ($r -eq 1058) { $code=3 }
          elseif ($r -eq 0) { $code=3; foreach ($i in 1..20) { if ((Last) -gt $before) { $code=0; break }; Start-Sleep -Milliseconds 500 } }
        } catch { $code=1 }
        finally { if ($null -eq $old) { Remove-ItemProperty $key $name -ErrorAction SilentlyContinue } else { Set-ItemProperty $key $name $old -Type DWord } }
        exit $code
        """;
    const string Enable = "try { Enable-ComputerRestore -Drive ($env:SystemDrive+'\\') -ErrorAction Stop } catch { exit 1 }\n";

    public static int Run(bool enable)
    {
        HelperPipe.Step("Windows noktayı oluşturuyor");
        var script = (enable ? Enable : "") + Create;
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script))) { UseShellExecute = false, CreateNoWindow = true })!;
        p.WaitForExit();
        return p.ExitCode;
    }
}
