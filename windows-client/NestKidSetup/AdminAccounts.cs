using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

/// <summary>
/// Moves administrator rights off the child's (games) account without creating a new profile:
/// Windows' own built-in Administrator (SID ...-500, present on every install, disabled by default)
/// is switched on with a parent-only password and hidden from the sign-in screen, and only then
/// are admin rights taken away from the other accounts. The games account stays as it is — same
/// profile, same games — just as a standard user, which is what keeps the gate un-removable.
/// </summary>
internal static class AdminAccounts
{
    private const string AdministratorsGroupSid = "S-1-5-32-544";
    private const string UsersGroupSid = "S-1-5-32-545";

    private sealed record LocalAccount(string Name, string Sid);

    public static void Run()
    {
        Console.WriteLine();
        Console.WriteLine("--- Права администратора ---");
        Console.WriteLine("Встроенный «Администратор» Windows станет единственным администратором ноутбука,");
        Console.WriteLine("а аккаунт с играми — обычным. Новый профиль не создаётся, игры остаются.");

        var builtIn = FindBuiltInAdministrator();
        if (builtIn == null)
        {
            Console.WriteLine("Не удалось найти встроенного администратора — шаг пропущен, права не изменены.");
            return;
        }

        var toDemote = OtherAdministrators(builtIn.Sid);
        if (toDemote.Count == 0)
        {
            Console.WriteLine("Других администраторов нет — всё уже настроено.");
            return;
        }

        Console.WriteLine();
        Console.WriteLine("Права администратора будут сняты с:");
        foreach (var account in toDemote) Console.WriteLine($"  • {account.Name}");
        Console.Write("Продолжить? (д/н): ");
        if (!IsYes(Console.ReadLine()))
        {
            Console.WriteLine("Шаг пропущен — права не изменены. ВНИМАНИЕ: пока ребёнок администратор, защиту можно отключить.");
            return;
        }

        Console.WriteLine();
        Console.WriteLine($"Придумайте пароль для «{builtIn.Name}». Его должна знать только мама — Windows будет");
        Console.WriteLine("спрашивать его при установке программ. ЗАПИШИТЕ его: восстановить этот пароль нельзя.");
        var password = ReadNewPassword();
        if (password == null)
        {
            Console.WriteLine("Пароль не задан — права не изменены.");
            return;
        }

        // 1) Enable the built-in Administrator with that password. Passed via an environment
        //    variable, never on a command line (visible in the process list).
        try
        {
            PowerShell(
                "$a = Get-LocalUser | Where-Object { $_.SID.Value -eq $env:NK_SID }; " +
                "Set-LocalUser -SID $a.SID -Password (ConvertTo-SecureString $env:NK_PW -AsPlainText -Force) -PasswordNeverExpires $true; " +
                "Enable-LocalUser -SID $a.SID",
                new() { ["NK_SID"] = builtIn.Sid, ["NK_PW"] = password });
        }
        catch (Exception e)
        {
            Console.WriteLine($"Не удалось включить администратора: {e.Message}");
            Console.WriteLine("Права НЕ изменены, чтобы ноутбук не остался без администратора.");
            return;
        }

        // 2) Hide it from the sign-in screen (UAC can still ask for it).
        using (var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\SpecialAccounts\UserList"))
        {
            key.SetValue(builtIn.Name, 0, RegistryValueKind.DWord);
        }

        // 3) Only now take admin rights from the others — keeping them in Users first.
        foreach (var account in toDemote)
        {
            try
            {
                PowerShell(
                    "try { Add-LocalGroupMember -SID $env:NK_USERS -Member $env:NK_SID -ErrorAction Stop } catch [Microsoft.PowerShell.Commands.MemberExistsException] {} ; " +
                    "Remove-LocalGroupMember -SID $env:NK_ADMINS -Member $env:NK_SID",
                    new() { ["NK_USERS"] = UsersGroupSid, ["NK_ADMINS"] = AdministratorsGroupSid, ["NK_SID"] = account.Sid });
                Console.WriteLine($"  ✓ {account.Name} — теперь обычный пользователь");
            }
            catch (Exception e)
            {
                Console.WriteLine($"  ✗ {account.Name}: {e.Message}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Готово. Администратор ноутбука: «{builtIn.Name}» (скрыт с экрана входа).");
        Console.WriteLine("Когда Windows попросит пароль администратора: «Больше вариантов» → «Использовать другую");
        Console.WriteLine($"учётную запись» → имя: .\\{builtIn.Name}, пароль — тот, что вы только что задали.");
        Console.WriteLine("Изменения вступят в силу после выхода из Windows или перезагрузки.");
    }

    private static LocalAccount? FindBuiltInAdministrator()
    {
        var json = PowerShell(
            "Get-LocalUser | Where-Object { $_.SID.Value -like 'S-1-5-21-*-500' } | " +
            "Select-Object @{n='Name';e={$_.Name}}, @{n='Sid';e={$_.SID.Value}} | ConvertTo-Json -Compress");
        return ParseAccounts(json).FirstOrDefault();
    }

    /// <summary>Local user accounts in Administrators other than the built-in one (Microsoft
    /// accounts included — they're members by SID).</summary>
    private static List<LocalAccount> OtherAdministrators(string builtInSid)
    {
        // Get-LocalGroupMember throws on groups holding orphaned/cloud SIDs (a known Windows bug),
        // hence the ADSI fallback that reads the same membership another way.
        var json = PowerShell(
            "$out = @(); " +
            "try { $out = @(Get-LocalGroupMember -SID S-1-5-32-544 -ErrorAction Stop | " +
            "  Where-Object { $_.ObjectClass -in 'User','Пользователь' } | " +
            "  ForEach-Object { [pscustomobject]@{ Name = $_.Name; Sid = $_.SID.Value } }) } " +
            "catch { $g = (Get-LocalGroup -SID S-1-5-32-544).Name; " +
            "  $grp = [ADSI]\"WinNT://$env:COMPUTERNAME/$g,group\"; " +
            "  $out = @(@($grp.psbase.Invoke('Members')) | ForEach-Object { $m = [ADSI]$_; " +
            "    if ($m.SchemaClassName -eq 'User') { [pscustomobject]@{ Name = $m.Name.Value; " +
            "      Sid = (New-Object Security.Principal.SecurityIdentifier($m.objectSid.Value, 0)).Value } } }) } " +
            "if ($out.Count -gt 0) { ConvertTo-Json -InputObject $out -Compress }");
        return ParseAccounts(json).Where(a => a.Sid != builtInSid).ToList();
    }

    private static List<LocalAccount> ParseAccounts(string json)
    {
        json = json.Trim();
        if (json.Length == 0) return new();
        if (json.StartsWith("{")) json = "[" + json + "]";
        return JsonSerializer.Deserialize<List<LocalAccount>>(json) ?? new();
    }

    private static string? ReadNewPassword()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            Console.Write("Пароль: ");
            var first = ReadMasked();
            if (first.Length < 6)
            {
                Console.WriteLine("Не короче 6 символов.");
                continue;
            }
            Console.Write("Повторите: ");
            if (ReadMasked() == first) return first;
            Console.WriteLine("Не совпадает, ещё раз.");
        }
        return null;
    }

    private static string ReadMasked()
    {
        var chars = new List<char>();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (chars.Count > 0)
                {
                    chars.RemoveAt(chars.Count - 1);
                    Console.Write("\b \b");
                }
                continue;
            }
            if (!char.IsControl(key.KeyChar))
            {
                chars.Add(key.KeyChar);
                Console.Write('*');
            }
        }
        Console.WriteLine();
        return new string(chars.ToArray());
    }

    private static bool IsYes(string? answer) =>
        answer?.Trim().ToLowerInvariant() is "д" or "да" or "y" or "yes" or "l";

    private static string PowerShell(string script, Dictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add("[Console]::OutputEncoding = [Text.Encoding]::UTF8; $ErrorActionPreference = 'Stop'; " + script);
        if (env != null)
        {
            foreach (var (k, v) in env) psi.Environment[k] = v;
        }
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("powershell не запустился");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException(error.Trim());
        return output;
    }
}
