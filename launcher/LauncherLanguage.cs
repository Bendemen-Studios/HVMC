using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace HVMCLauncher.Localization;

// The preference lives outside the installed binaries and survives launcher updates.
internal static class LauncherLanguage
{
    private static readonly string PreferencePath = GetPreferencePath();
    public static string Current { get; private set; } = Load();
    public static bool IsEnglish => Current == "en";

    private static string GetPreferencePath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root))
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(root, "Bendemen", "HVMC", "language.txt");
    }

    private static string Load()
    {
        try { return File.ReadAllText(PreferencePath).Trim() == "en" ? "en" : "nl"; }
        catch { return "nl"; }
    }

    public static bool TrySet(string language)
    {
        if (language != "nl" && language != "en") return false;
        if (Current == language) return true;
        var temporary = PreferencePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PreferencePath)!);
            File.WriteAllText(temporary, language);
            File.Move(temporary, PreferencePath, overwrite: true);
            Current = language;
            return true;
        }
        catch { return false; }
        finally { try { File.Delete(temporary); } catch { } }
    }

    private static readonly Dictionary<string,string> English = new(StringComparer.Ordinal)
    {
        ["LICENTIE ACTIVEREN"] = "ACTIVATE LICENSE",
        ["Plak de licentiecode of activatielink van je beheerder."] = "Paste the license code or activation link from your administrator.",
        ["SPELEN"] = "PLAY",
        ["AFSLUITEN"] = "EXIT",
        ["MINECRAFT DRAAIT"] = "MINECRAFT RUNNING",
        ["OPNIEUW DOWNLOADEN"] = "DOWNLOAD AGAIN",
        ["Klaar om te spelen."] = "Ready to play.",
        ["Launcher controleren..."] = "Checking launcher...",
        ["Controleren op updates..."] = "Checking for updates...",
        ["Activeer eenmalig de licentie voor deze pc."] = "Activate this PC's license once to get started.",
        ["Versie controleren..."] = "Checking version...",
        ["Launcherversie gecontroleerd."] = "Launcher version verified.",
        ["Update vereist. Wacht tot de updater klaar is en de launcher opnieuw start."] = "Update required. Wait for the updater to finish and restart the launcher.",
        ["Update gereed. Launcher wordt opnieuw gestart..."] = "Update ready. Restarting launcher...",
        ["Update vereist. Klik op Updates controleren om opnieuw te proberen."] = "Update required. Click Check for updates to try again.",
        ["Versiecontrole mislukt. Controleer je internetverbinding en klik op Updates controleren."] = "Version check failed. Check your internet connection and click Check for updates.",
        ["Pc-autorisatie mislukt. Klik op Updates controleren om opnieuw te proberen."] = "PC authorization failed. Click Check for updates to try again.",
        ["Pc geautoriseerd. Klaar om te spelen."] = "PC authorized. Ready to play.",
        ["PC-licentie geactiveerd. Klaar om te spelen."] = "PC license activated. Ready to play.",
        ["Pc-autorisatie mislukt."] = "PC authorization failed.",
        ["Pc-autorisatie mislukt"] = "PC authorization failed",
        ["HVMC content synchroniseren..."] = "Synchronizing HVMC content...",
        ["Minecraft voorbereiden..."] = "Preparing Minecraft...",
        ["Vrij Minecraft-account zoeken..."] = "Finding an available Minecraft account...",
        ["Minecraft starten..."] = "Starting Minecraft...",
        ["Minecraft draait."] = "Minecraft is running.",
        ["Minecraft is gestopt. Start opnieuw om een account te lenen."] = "Minecraft has stopped. Play again to borrow an account.",
        ["Minecraft is gestopt of kon niet starten."] = "Minecraft has stopped or could not start.",
        ["Minecraft starten mislukt"] = "Minecraft failed to start",
        ["Vorige Minecraft-sessie wordt afgesloten..."] = "Closing the previous Minecraft session...",
        ["Minecraft-bestanden controleren..."] = "Checking Minecraft files...",
        ["Verbinding met HVMC-server tijdelijk verloren; opnieuw proberen..."] = "Connection to the HVMC server temporarily lost; retrying...",
        ["Je bent geblokkeerd, Neem contact op met info@bendemen.nl voor meer informatie."] = "You have been blocked. Contact info@bendemen.nl for more information.",
        ["Je bent geblokkeerd. Neem contact op met info@bendemen.nl voor meer informatie."] = "You have been blocked. Contact info@bendemen.nl for more information.",
        ["Deze pc is geblokkeerd."] = "This PC is blocked.",
        ["HVMC-bestanden opnieuw downloaden..."] = "Downloading HVMC files again...",
        ["HVMC-bestanden controleren en bijwerken..."] = "Checking and updating HVMC files...",
        ["Nieuwe launcher gedownload. Launcher wordt bijgewerkt..."] = "New launcher downloaded. Updating the launcher...",
        ["Updater is offline. Bestaande versie wordt gebruikt."] = "Updater is offline. Using the installed version.",
        ["Accountserver reageerde niet goed. Opnieuw proberen..."] = "Account server did not respond correctly. Retrying...",
        ["Account kon niet automatisch worden vrijgegeven."] = "The account could not be released automatically.",
        ["HVMC content opnieuw downloaden..."] = "Downloading HVMC content again...",
        ["HVMC content is bijgewerkt. Klaar om te spelen."] = "HVMC content updated. Ready to play.",
        ["Opnieuw downloaden mislukt."] = "Redownload failed.",
        ["Opnieuw downloaden mislukt"] = "Redownload failed",
        ["De accountserver is niet bereikbaar. Controleer je internetverbinding en probeer het opnieuw."] = "The account server is unavailable. Check your internet connection and try again.",
        ["De accountserver of downloadserver is niet bereikbaar. Controleer je internetverbinding en probeer het opnieuw."] = "The account or download server is unavailable. Check your internet connection and try again.",
        ["De verbinding met de accountserver duurde te lang. Probeer het opnieuw."] = "The connection to the account server timed out. Try again.",
        ["De verbinding duurde te lang. Probeer het opnieuw."] = "The connection timed out. Try again.",
        ["De accountserver stuurde een ongeldig antwoord. Probeer het opnieuw."] = "The account server returned an invalid response. Try again.",
        ["HVMC heeft geen toegang tot de benodigde bestanden. Start de launcher opnieuw of controleer de bestandsrechten."] = "HVMC cannot access the required files. Restart the launcher or check file permissions.",
        ["HVMC heeft geen toegang tot de benodigde bestanden."] = "HVMC cannot access the required files.",
        ["HVMC kon een bestand niet lezen of schrijven. Controleer of de launcher toegang heeft tot de map."] = "HVMC could not read or write a file. Check whether the launcher has access to the folder.",
        ["HVMC kon een bestand niet lezen of schrijven. Controleer de bestandsrechten."] = "HVMC could not read or write a file. Check file permissions.",
        ["Er is een onverwachte fout opgetreden."] = "An unexpected error occurred.",
        ["Geen aanvullende foutdetails beschikbaar."] = "No additional error details available.",
        ["HVMC kon de benodigde bestanden niet bijwerken."] = "HVMC could not update the required files.",
        ["Oorzaak:"] = "Cause:",
        ["Het volledige logbestand staat hier:"] = "The full log file is here:",
        ["Wil je het opnieuw proberen?"] = "Do you want to try again?",
        ["Modpack nog niet geïnstalleerd"] = "Modpack not installed yet",
        ["Modpackstatus onbekend"] = "Modpack status unknown",
        ["Modpackstatus niet leesbaar"] = "Modpack status unreadable",
        ["Versie:"] = "Version:",
        ["Taal kon niet worden opgeslagen."] = "Could not save the language preference.",
        ["HVMC starten mislukt"] = "HVMC failed to start",
        ["HVMC kan het huidige uitvoerbare bestand niet vinden."] = "HVMC cannot find the current executable.",
        ["Gedownloade launcher heeft een afwijkende versie."] = "The downloaded launcher has an unexpected version.",
        ["Vul de 10-karakter HVMC licentiecode of activatielink in."] = "Enter the 10-character HVMC license code or activation link.",
        ["Ongeldige pc-autorisatie-response."] = "Invalid PC authorization response.",
        ["De server gaf geen pc-token terug."] = "The server did not return a PC token.",
        ["De accountserver gaf een ongeldige pc-token terug."] = "The account server returned an invalid PC token.",
        ["Deze pc is niet geautoriseerd."] = "This PC is not authorized.",
        ["Deze pc is nog niet geautoriseerd."] = "This PC is not authorized yet.",
        ["Deze pc moet eenmalig worden geautoriseerd."] = "This PC requires one-time authorization.",
        ["Deze PC-licentie is ingetrokken."] = "This PC license has been revoked.",
        ["Ongeldige pc-autorisatie."] = "Invalid PC authorization.",
        ["Deze pc is door een beheerder geblokkeerd."] = "This PC has been blocked by an administrator.",
        ["Ongeldige autorisatiecode."] = "Invalid authorization code.",
        ["Deze pc is al geautoriseerd of geblokkeerd."] = "This PC is already authorized or blocked.",
        ["Licentiecode is ongeldig, verlopen of al gebruikt."] = "The license code is invalid, expired or already used.",
        ["Geen vrij gekoppeld Minecraft-account beschikbaar."] = "No linked Minecraft account is currently available.",
        ["Geen van de beschikbare Microsoft-accounts kon worden gebruikt. Controleer de accountkoppelingen in het HVMC Account Dashboard."] = "None of the available Microsoft accounts could be used. Check the linked accounts in the HVMC Account Dashboard.",
        ["PC-licentie of accountsessie is niet meer actief."] = "The PC license or account session is no longer active.",
        ["Minecraft-sessie is niet meer actief."] = "The Minecraft session is no longer active.",
        ["De accountserver gaf geen accountgegevens terug."] = "The account server did not return account details.",
        ["De accountserver gaf onvolledige accountgegevens terug."] = "The account server returned incomplete account details.",
        ["De accountserver gaf een lege response terug."] = "The account server returned an empty response.",
        ["Onbekende fout bij het ophalen van een Minecraft-account."] = "Unknown error while obtaining a Minecraft account.",
        ["Onbekende serverfout."] = "Unknown server error.",
        ["De goedgekeurde modpack bevat ongeldige Minecraft/Fabric-versiegegevens."] = "The approved modpack contains invalid Minecraft/Fabric version information.",
        ["De Fabric-versie kon niet uit het goedgekeurde profiel worden gelezen."] = "Could not read the Fabric version from the approved profile.",
        ["De ingebouwde HVMC updater ontbreekt in deze launcher-build."] = "The bundled HVMC updater is missing from this launcher build.",
        ["De ingebouwde HVMC updater kon niet worden geopend."] = "The bundled HVMC updater could not be opened.",
        ["HVMC updater kon niet worden gestart."] = "The HVMC updater could not start.",
        ["De pc-token bevat ongeldige tekens."] = "The PC token contains invalid characters.",
        ["Minecraft-download mislukt."] = "Minecraft download failed.",
        ["De gedownloade HVMC-launcher lijkt ongeldig of te klein."] = "The downloaded HVMC launcher appears invalid or too small.",
        ["SHA-256-checksum ontbreekt of is ongeldig voor de Windows-launcher."] = "The Windows launcher SHA-256 checksum is missing or invalid.",
        ["SHA-256-controle van de Windows-launcher is mislukt."] = "Windows launcher SHA-256 verification failed.",
        ["De gedownloade Windows-launcher heeft geen geldige EXE-header."] = "The downloaded Windows launcher has an invalid EXE header.",
        ["Geselecteerde release is gewijzigd; update afgebroken."] = "The selected release changed; update cancelled.",
        ["Nieuwe launcher is te klein of ongeldig."] = "The new launcher is too small or invalid.",
        ["Geselecteerde release gewijzigd; update afgebroken."] = "The selected release changed; update cancelled.",
        ["Voor dit platform is geen automatische launcher-update beschikbaar."] = "Automatic launcher updates are unavailable on this platform.",
        ["tar kon niet worden gestart."] = "Could not start tar."
    };

    // Match complete known message templates; keep version numbers, account names,
    // paths and diagnostic data intact instead of translating arbitrary text.
    private static readonly (Regex pattern, string replacement)[] Templates =
    {
        (new Regex(@"^(.+) geselecteerd\.$"), "$1 selected."),
        (new Regex(@"^(Fabric .+ / Minecraft .+) controleren\.\.\.$"), "Checking $1..."),
        (new Regex(@"^Minecraft-download opnieuw proberen \((.+)\)\.\.\.$"), "Retrying Minecraft download ($1)..."),
        (new Regex(@"^Nieuwe HVMC-versie (.+) gevonden\. Update wordt gedownload\.\.\.$"), "New HVMC version $1 found. Downloading update..."),
        (new Regex(@"^HVMC (.+) wordt automatisch bijgewerkt\.\.\.$"), "Automatically updating HVMC $1..."),
        (new Regex(@"^HVMC (.+) downloaden\.\.\. (.+)$"), "Downloading HVMC $1... $2"),
        (new Regex(@"^HVMC (.+) is gedownload\. Launcher wordt stil bijgewerkt\.\.\.$"), "HVMC $1 downloaded. Updating the launcher silently..."),
        (new Regex(@"^HVMC (.+) wordt opnieuw gestart\.\.\.$"), "Restarting HVMC $1..."),
        (new Regex(@"^Account vrijgeven mislukt \(HTTP (.+)\)\.$"), "Failed to release account (HTTP $1)."),
        (new Regex(@"^Minecraft is direct afgesloten \(exitcode (.+)\)\. Bekijk het logbestand: (.+)$"), "Minecraft closed immediately (exit code $1). See log: $2"),
        (new Regex(@"^Minecraft kon niet worden gedownload\. Details staan in: (.+)$"), "Minecraft could not be downloaded. Details: $1"),
        (new Regex(@"^Gebundelde Fabric ontbreekt: (.+)$"), "Bundled Fabric is missing: $1"),
        (new Regex(@"^HVMC content-update is mislukt \(foutcode (.+)\)\. Minecraft wordt niet gestart\.$"), "HVMC content update failed (error code $1). Minecraft will not start."),
        (new Regex(@"^Ongeldige launcher-versie: (.+)$"), "Invalid launcher version: $1"),
        (new Regex(@"^Download onvolledig: (.+) van (.+) bytes ontvangen\.$"), "Incomplete download: received $1 of $2 bytes."),
        (new Regex(@"^SHA-256-manifest kon niet worden gecontroleerd \(HTTP (.+)\)\.$"), "Could not verify SHA-256 manifest (HTTP $1)."),
        (new Regex(@"^Release (.+) heeft een afwijkende bestandsversie\. De bestaande launcher blijft behouden\.$"), "Release $1 has an unexpected file version. Keeping the installed launcher."),
        (new Regex(@"^SHA-256-checksum ontbreekt voor (.+)\.$"), "SHA-256 checksum missing for $1."),
        (new Regex(@"^SHA-256-controle mislukt voor (.+)\.$"), "SHA-256 verification failed for $1.")
    };

    public static string T(string text)
    {
        if (!IsEnglish) return text;
        if (English.TryGetValue(text, out var value)) return value;
        foreach (var (pattern, replacement) in Templates)
            if (pattern.IsMatch(text)) return pattern.Replace(text, replacement, 1);
        return text;
    }
}
