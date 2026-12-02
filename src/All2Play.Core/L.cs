using System.Globalization;

namespace All2PlayAudio;

/// <summary>Texts of the user interface: Russian, German, English.</summary>
public static class L
{
    public static readonly string[] Languages = ["auto", "ru", "de", "en"];

    public static string Lang { get; private set; } = "ru";

    public static void Set(string? setting)
    {
        Lang = setting is "ru" or "de" or "en" ? setting : Detect();
    }

    private static string Detect()
    {
        var c = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        if (CultureInfo.CurrentUICulture.Name.Length == 0)
        {
            // invariant mode (Linux build without ICU): the language of the session, e.g. LANG=de_DE.UTF-8
            var env = new[] { "LC_ALL", "LC_MESSAGES", "LANG", "LANGUAGE" }
                .Select(Environment.GetEnvironmentVariable)
                .FirstOrDefault(v => !string.IsNullOrEmpty(v) && v != "C" && v != "POSIX");
            c = env != null && env.Length >= 2 ? env[..2].ToLowerInvariant() : "en";
        }
        return c is "ru" or "de" ? c : "en";
    }

    private static string T(string ru, string de, string en) => Lang switch
    {
        "de" => de,
        "en" => en,
        _ => ru,
    };

    public static string LanguageName(string code) => code switch
    {
        "ru" => "Русский",
        "de" => "Deutsch",
        "en" => "English",
        _ => T("Как в системе", "Wie im System", "System language"),
    };

    public static string Devices => T("AirPlay-устройства", "AirPlay-Geräte", "AirPlay devices");
    public static string Searching => T("Поиск устройств…", "Suche nach Geräten…", "Searching for devices…");
    public static string Connecting => T("подключение…", "verbinde…", "connecting…");
    public static string VolumeOff => T("Громкость AirPlay: выкл.", "AirPlay-Lautstärke: aus", "AirPlay volume: off");
    public static string Volume(int v) => T($"Громкость AirPlay: {v}%", $"AirPlay-Lautstärke: {v} %", $"AirPlay volume: {v}%");
    public static string VolumeSlider => T("Ползунок громкости…", "Lautstärkeregler…", "Volume slider…");
    public static string Settings => T("Настройки", "Einstellungen", "Settings");
    public static string MuteLocal => T("Выключать звук компьютера во время трансляции", "PC-Ton während der Übertragung stummschalten", "Mute this PC while streaming");
    public static string Reconnect => T("Подключаться к последним устройствам при запуске", "Beim Start mit den letzten Geräten verbinden", "Reconnect to the last devices on start");
    public static string AutoResume => T("Переподключать устройство, если оно само остановилось", "Gerät neu verbinden, wenn es von selbst stoppt", "Reconnect a device that stops by itself");
    public static string Version(string v) => T($"Версия {v}", $"Version {v}", $"Version {v}");
    public static string Autostart => OperatingSystem.IsWindows()
        ? T("Запускать вместе с Windows", "Mit Windows starten", "Start with Windows")
        : T("Запускать при входе в систему", "Bei der Anmeldung starten", "Start at login");
    public static string VerboseLog => T("Подробный журнал", "Ausführliches Protokoll", "Verbose log");
    public static string OpenLog => T("Открыть журнал", "Protokoll öffnen", "Open log");
    public static string ForgetPasswords => T("Забыть сохранённые пароли", "Gespeicherte Passwörter vergessen", "Forget saved passwords");
    public static string Language => T("Язык", "Sprache", "Language");
    public static string StopAll => T("Остановить всё", "Alle stoppen", "Stop all");
    public static string Exit => T("Выход", "Beenden", "Exit");
    public static string AutostartTitle => "Autostart";
    public static string NeedsPasswordHint => T("Нужен пароль — выберите устройство в меню.", "Passwort nötig – Gerät im Menü auswählen.", "Password needed – choose the device in the menu.");
    public static string ConnectFailed(string d) => T($"Не удалось подключиться к «{d}»", $"Verbindung zu „{d}“ fehlgeschlagen", $"Could not connect to “{d}”");
    public static string Disconnected(string d) => T($"«{d}» отключено", $"„{d}“ getrennt", $"“{d}” disconnected");
    public static string AlreadyRunning => T("All2Play Audio уже запущен (значок в области уведомлений).", "All2Play Audio läuft bereits (Symbol im Infobereich).", "All2Play Audio is already running (icon in the notification area).");

    // sound source
    public static string SoundSource => T("Источник звука", "Tonquelle", "Sound source");
    public static string AllSound => T("Весь звук компьютера", "Gesamter PC-Ton", "All sound of this PC");
    public static string SelectedApps => T("Только выбранные приложения", "Nur ausgewählte Apps", "Selected apps only");
    public static string AppsHeader => T("Приложения:", "Apps:", "Apps:");
    public static string NoApps => T("Сейчас нет приложений со звуком", "Gerade keine Apps mit Ton", "No apps playing sound right now");
    public static string SilentOutput => T("Выход, которым можно пожертвовать", "Ausgang, der geopfert werden darf", "Output that may be sacrificed");
    public static string SilentHint => T(
        "На время трансляции выбранные приложения переключаются на этот выход, а он выключается — на компьютере их не слышно.",
        "Während der Übertragung werden die ausgewählten Apps auf diesen Ausgang gelegt und er wird stummgeschaltet – am PC hört man sie nicht.",
        "While streaming, the selected apps are moved to this output and it is muted, so they are not heard on this PC.");
    public static string NoSilent => T("Никаким (приложения звучат и на компьютере)", "Keiner (Apps sind auch am PC zu hören)", "None (apps are also heard on this PC)");
    public static string CurrentOutput => T("(текущий выход — нельзя)", "(aktueller Ausgang – nicht möglich)", "(current output – not possible)");
    public static string SilentAutoPicked(string d) => T(
        $"Выбранные приложения во время трансляции будут звучать только через AirPlay (их выход: «{d}»). Изменить: «Источник звука → Выход, которым можно пожертвовать».",
        $"Ausgewählte Apps sind während der Übertragung nur über AirPlay zu hören (ihr Ausgang: „{d}“). Ändern: „Tonquelle → Ausgang, der geopfert werden darf“.",
        $"While streaming, the selected apps are heard via AirPlay only (their output: “{d}”). Change it under “Sound source → Output that may be sacrificed”.");
    public static string SilentNotChosen => T(
        "Выберите в «Источник звука → Выход, которым можно пожертвовать» неиспользуемый выход — иначе приложения будут звучать и на компьютере.",
        "Unter „Tonquelle → Ausgang, der geopfert werden darf“ einen unbenutzten Ausgang wählen – sonst sind die Apps auch am PC zu hören.",
        "Choose an unused output under “Sound source → Output that may be sacrificed”, otherwise the apps are also heard on this PC.");

    // Linux: the virtual output "All2Play"
    public static string SinkOnly => T("Только выбранные программы (выход «All2Play»)", "Nur ausgewählte Programme (Ausgang „All2Play“)", "Selected programs only (output “All2Play”)");
    public static string SinkHint => T(
        "Отмеченные программы во время трансляции звучат только в AirPlay. Вручную: в pavucontrol выбрать для программы выход «All2Play».",
        "Angehakte Programme sind während der Übertragung nur über AirPlay zu hören. Von Hand: in pavucontrol für das Programm den Ausgang „All2Play“ wählen.",
        "Checked programs are heard on AirPlay only while streaming. By hand: choose the output “All2Play” for a program in pavucontrol.");
    public static string OpenSoundSettings => T("Открыть настройки звука", "Toneinstellungen öffnen", "Open sound settings");
    public static string MissingTools(string problem) => T(
        $"Не найден pactl/parec ({problem}). Установите: sudo apt install pulseaudio-utils",
        $"pactl/parec nicht gefunden ({problem}). Installieren: sudo apt install pulseaudio-utils",
        $"pactl/parec not found ({problem}). Install: sudo apt install pulseaudio-utils");

    // password dialog
    public static string PasswordTitle => T("AirPlay — пароль", "AirPlay – Passwort", "AirPlay – password");
    public static string PasswordFor(string d) => T($"Пароль AirPlay для «{d}»:", $"AirPlay-Passwort für „{d}“:", $"AirPlay password for “{d}”:");
    public static string Remember => T("Запомнить", "Merken", "Remember");
    public static string Cancel => T("Отмена", "Abbrechen", "Cancel");

    // errors that reach the user
    public static string PasswordRequired(string d) => T($"Для «{d}» нужен пароль", $"„{d}“ braucht ein Passwort", $"“{d}” needs a password");
    public static string NoConnection(string ep) => T($"Нет соединения с {ep}", $"Keine Verbindung zu {ep}", $"No connection to {ep}");
    public static string OtherNetwork => T(
        "Устройство в другой сети, чем этот компьютер (например, гостевая сеть) — подключите компьютер к той же сети.",
        "Das Gerät ist in einem anderen Netz als dieser Computer (z. B. Gastnetz) – den Computer mit demselben Netz verbinden.",
        "The device is in another network than this computer (e.g. a guest network) – connect the computer to the same network.");
    public static string ConnectionClosed => T("Устройство закрыло соединение", "Das Gerät hat die Verbindung geschlossen", "The device closed the connection");
    public static string ConnectionLost(string m) => T($"Соединение потеряно: {m}", $"Verbindung verloren: {m}", $"Connection lost: {m}");
    public static string NeedsPin => T("устройство требует PIN или пароль (проверьте настройку доступа на устройстве)", "das Gerät verlangt eine PIN oder ein Passwort (Zugriffseinstellung am Gerät prüfen)", "the device asks for a PIN or password (check its access setting)");
    public static string TooManyAttempts => T("слишком много попыток", "zu viele Versuche", "too many attempts");
    public static string DeviceBusy => T("устройство занято", "das Gerät ist belegt", "the device is busy");
    public static string PairingNotConfirmed => T("устройство не подтвердило сопряжение", "das Gerät hat die Kopplung nicht bestätigt", "the device did not confirm the pairing");
}
