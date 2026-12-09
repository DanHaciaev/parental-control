using System.Diagnostics;
using Microsoft.Win32;
using NestKidCommon;

// Nest Kid for Windows — installer. Run as administrator (the manifest asks for it), from the
// parent's admin account. Fresh machine: pairs with a code from the parent's phone and installs.
// Already paired: offers to update the protection in place or to remove Nest Kid completely.

using var http = new HttpClient();
Console.OutputEncoding = System.Text.Encoding.UTF8;

const string ServiceName = "NestKidService";
var installDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NestKid");

Console.WriteLine("=== Nest Kid — настройка ноутбука ===");
Console.WriteLine();

if (DeviceConfig.Load() != null)
{
    Console.WriteLine("Этот ноутбук уже привязан к Nest.");
    Console.WriteLine("  1 — обновить защиту (привязка сохранится)");
    Console.WriteLine("  2 — полностью удалить Nest Kid с ноутбука");
    Console.WriteLine("  Enter — выйти");
    Console.Write("Выбор: ");
    var choice = Console.ReadLine()?.Trim();
    if (choice == "1")
    {
        Install();
        AdminAccounts.Run();
        Finish("Защита обновлена.");
    }
    else if (choice == "2")
    {
        Uninstall();
        Finish("Nest Kid удалён с ноутбука. Не забудьте отвязать ноутбук в приложении на телефоне.");
    }
    return;
}

Console.Write("Введите код с телефона мамы (6 цифр): ");
var rawCode = Console.ReadLine() ?? "";
var code = new string(rawCode.Where(char.IsDigit).ToArray());
if (code.Length != 6)
{
    Finish("Код должен состоять из 6 цифр.");
    return;
}

var authClient = new FirebaseAuthClient(http, FirebaseConfig.ApiKey);
var firestore = new FirestoreRestClient(http);

Console.WriteLine();
Console.WriteLine("Подключаемся...");

AuthResult auth;
try
{
    auth = await authClient.SignUpAnonymouslyAsync();
}
catch (Exception e)
{
    Finish($"Не удалось подключиться: {e.Message}");
    return;
}

var deviceUid = auth.LocalId;

var codeDoc = await firestore.GetDocumentAsync(auth.IdToken, $"pairingCodes/{code}");
if (codeDoc == null)
{
    Finish("Код не найден. Проверьте, что ввели его правильно.");
    return;
}
if (codeDoc.TryGetValue("used", out var usedVal) && usedVal is true)
{
    Finish("Этот код уже использован. Сгенерируйте новый код на телефоне мамы.");
    return;
}
if (codeDoc.TryGetValue("expiresAt", out var expiresVal) && expiresVal is DateTime expiresAt && expiresAt < DateTime.UtcNow)
{
    Finish("Код истёк. Сгенерируйте новый код на телефоне мамы.");
    return;
}
if (!codeDoc.TryGetValue("familyId", out var familyIdVal) || familyIdVal is not string familyId || familyId.Length == 0)
{
    Finish("Некорректный код.");
    return;
}

Console.WriteLine("Код принят, привязываем устройство...");

var created = await firestore.CreateDocumentAsync(auth.IdToken, $"families/{familyId}/devices", deviceUid, new Dictionary<string, object?>
{
    ["type"] = "windows",
    ["label"] = "Ноутбук",
    ["loginGate"] = true,
    ["createdAt"] = DateTime.UtcNow
});
if (!created)
{
    Finish("Не удалось привязать устройство. Возможно, правила Firestore ещё не опубликованы — " +
           "обратитесь к тому, кто настраивал приложение.");
    return;
}

try
{
    await firestore.PatchDocumentAsync(auth.IdToken, $"pairingCodes/{code}", new Dictionary<string, object?> { ["used"] = true });
}
catch
{
    // Best-effort — the device is paired either way; the code just lingers until its 15-min TTL.
}

new DeviceConfig { FamilyId = familyId, DeviceId = deviceUid, RefreshToken = auth.RefreshToken }.Save();

// The offline-code secret: kept locally (admin-only folder) and handed to the parents once.
var secret = OfflineCode.NewSecret();
OfflineSecret.Save(secret);
try
{
    await firestore.CreateDocumentAsync(auth.IdToken, $"families/{familyId}/devices/{deviceUid}/secrets", "offline",
        new Dictionary<string, object?> { ["secret"] = Convert.ToBase64String(secret) });
}
catch
{
    // The service retries the upload on its first sync.
}

Console.WriteLine("Устройство привязано.");
Install();
AdminAccounts.Run();
Finish("Готово! Теперь после каждого входа в Windows ноутбук будет закрыт, пока мама не разрешит вход на телефоне.");

// ---------------------------------------------------------------------------------------------

void Install()
{
    Console.WriteLine("Устанавливаем защиту...");

    // Config/state folder: Administrators + SYSTEM only — the child's account can't read the
    // device credentials or the code secret.
    Directory.CreateDirectory(DeviceConfig.ConfigDir);
    Run("icacls", $"\"{DeviceConfig.ConfigDir}\" /inheritance:r /grant:r \"*S-1-5-18:(OI)(CI)F\" \"*S-1-5-32-544:(OI)(CI)F\"");

    // Program files: copied into Program Files so a non-admin user can't swap the executables.
    Run("sc.exe", $"stop {ServiceName}", ignoreFailure: true);
    WaitForServiceStop();
    Directory.CreateDirectory(installDir);
    foreach (var name in new[] { "NestKidService.exe", "NestKidGate.exe", "NestKidSetup.exe" })
    {
        var source = Path.Combine(AppContext.BaseDirectory, name);
        var target = Path.Combine(installDir, name);
        // Re-running setup from the install folder itself: the files are already in place.
        if (File.Exists(source) && !string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(source, target, overwrite: true);
        }
    }
    var serviceExe = Path.Combine(installDir, "NestKidService.exe");
    if (!File.Exists(serviceExe) || !File.Exists(Path.Combine(installDir, "NestKidGate.exe")))
    {
        throw new FileNotFoundException("NestKidService.exe и NestKidGate.exe должны лежать рядом с установщиком.");
    }

    Run("sc.exe", $"delete {ServiceName}", ignoreFailure: true);
    Run("sc.exe", $"create {ServiceName} binPath= \"{serviceExe}\" start= auto obj= LocalSystem DisplayName= \"Nest Kid\"");
    Run("sc.exe", $"description {ServiceName} \"Родительский контроль Nest: вход в Windows только с разрешения родителя\"");
    Run("sc.exe", $"failure {ServiceName} reset= 86400 actions= restart/2000/restart/2000/restart/2000");

    // Also in Safe Mode — otherwise booting into it would skip the gate.
    foreach (var mode in new[] { "Minimal", "Network" })
    {
        using var key = Registry.LocalMachine.CreateSubKey($@"SYSTEM\CurrentControlSet\Control\SafeBoot\{mode}\{ServiceName}");
        key.SetValue("", "Service");
    }

    // Policies only an administrator can change. Waking up does NOT ask for the Windows PIN — the
    // Nest Kid screen is the lock: opening the lid goes straight to it (or back to the game while
    // time is left). Sleep time isn't counted (Worker skips long gaps between ticks). The PIN is
    // still asked when the laptop is switched on or restarted. Closing the lid sleeps.
    SetPowerPolicy("0e796bdb-100d-47d6-a2d5-f7d2daa51f51", 0); // no sign-in on wake
    SetPowerPolicy("5CA83367-6E45-459F-A27B-476B1D01C936", 1); // lid close → sleep

    // The built-in Administrator is hidden from the sign-in screen (AdminAccounts), which also
    // hides it from the UAC prompt — leaving only a "Нет" button. With this policy UAC always
    // shows "user name + password" fields instead, so the parent can type .\Администратор.
    using (var credUi = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\CredUI"))
    {
        credUi.SetValue("EnumerateAdministrators", 0, RegistryValueKind.DWord);
    }

    Run("sc.exe", $"start {ServiceName}");
}

void Uninstall()
{
    Run("sc.exe", $"stop {ServiceName}", ignoreFailure: true);
    WaitForServiceStop();
    Run("sc.exe", $"delete {ServiceName}", ignoreFailure: true);
    foreach (var mode in new[] { "Minimal", "Network" })
    {
        Registry.LocalMachine.DeleteSubKeyTree($@"SYSTEM\CurrentControlSet\Control\SafeBoot\{mode}\{ServiceName}", throwOnMissingSubKey: false);
    }
    foreach (var setting in new[] { "0e796bdb-100d-47d6-a2d5-f7d2daa51f51", "5CA83367-6E45-459F-A27B-476B1D01C936" })
    {
        Registry.LocalMachine.DeleteSubKeyTree($@"SOFTWARE\Policies\Microsoft\Power\PowerSettings\{setting}", throwOnMissingSubKey: false);
    }
    // Task Manager may still be switched off for the child's account if the gate was up.
    foreach (var sid in Registry.Users.GetSubKeyNames())
    {
        using var key = Registry.Users.OpenSubKey($@"{sid}\Software\Microsoft\Windows\CurrentVersion\Policies\System", writable: true);
        key?.DeleteValue("DisableTaskMgr", throwOnMissingValue: false);
    }
    TryDeleteDirectory(DeviceConfig.ConfigDir);
    // Our own exe may be running from there — whatever can't be deleted now is left behind.
    TryDeleteDirectory(installDir);
}

static void SetPowerPolicy(string settingGuid, int value)
{
    using var key = Registry.LocalMachine.CreateSubKey($@"SOFTWARE\Policies\Microsoft\Power\PowerSettings\{settingGuid}");
    key.SetValue("ACSettingIndex", value, RegistryValueKind.DWord);
    key.SetValue("DCSettingIndex", value, RegistryValueKind.DWord);
}

static void WaitForServiceStop()
{
    for (var i = 0; i < 20; i++)
    {
        if (!Process.GetProcessesByName("NestKidService").Any()) return;
        Thread.Sleep(500);
    }
}

static void TryDeleteDirectory(string path)
{
    try
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }
    catch
    {
        // Partially removed — harmless leftovers.
    }
}

static void Finish(string message)
{
    Console.WriteLine();
    Console.WriteLine(message);
    Console.WriteLine();
    Console.WriteLine("ВАЖНО: учётная запись, под которой играет ребёнок, должна быть ОБЫЧНОЙ (не администратором),");
    Console.WriteLine("а пароль администратора должен знать только родитель — иначе защиту можно отключить.");
    Console.WriteLine();
    Console.WriteLine("Нажмите Enter для выхода...");
    Console.ReadLine();
}

static void Run(string fileName, string arguments, bool ignoreFailure = false)
{
    var psi = new ProcessStartInfo(fileName, arguments)
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true
    };
    using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {fileName}");
    process.WaitForExit();
    if (process.ExitCode != 0 && !ignoreFailure)
    {
        var stderr = process.StandardError.ReadToEnd() + process.StandardOutput.ReadToEnd();
        throw new InvalidOperationException($"{fileName} {arguments} exited {process.ExitCode}: {stderr}");
    }
}
