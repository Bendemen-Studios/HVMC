# HVMC op ChromeOS

## Doel

HVMC krijgt een aparte Android-app voor Chromebooks. De bestaande Avalonia-desktoplauncher wordt niet via Crostini verpakt. De Android-app gebruikt een Minecraft Java-runtime die geschikt is voor Android/ChromeOS-hardware.

Als technische basis onderzoeken we [AngelAuraMC/Amethyst-Android](https://github.com/AngelAuraMC/Amethyst-Android), de actieve opvolger van de oorspronkelijke PojavLauncher. Amethyst ondersteunt Minecraft Java, Fabric en recente Minecraft-versies. HVMC moet daar nog de eigen organisatie-/pc-registratie, accountpool, centrale modpack en goedgekeurde updates op aansluiten. Alleen de upstream-app hernoemen is dus niet voldoende voor een officiële HVMC-release.

## Distributie

Alle officiële bestanden worden gepubliceerd bij **GitHub Releases** van deze repository. Er komen twee distributieroutes:

1. **Rechtstreekse APK-download** — scholen downloaden het APK-bestand uit de officiële HVMC GitHub Release en installeren het op Chromebooks waarop Android-apps en installatie van het bestand door het schoolbeleid zijn toegestaan.
2. **Managed Google Play** — dezelfde ondertekende APK wordt als private Android-app beschikbaar gemaakt. De schoolbeheerder kan deze daarna via Google Admin Console toestaan of geforceerd installeren.

Een APK-bestand uit GitHub verschijnt niet automatisch in Managed Google Play. De APK moet als private app worden gepubliceerd via de Google Play-/Managed Google Play-beheeromgeving. Google ondersteunt hiervoor het uploaden van een APK of AAB vanuit de Admin Console. Daarna kan de school de app aan gebruikers of organisatie-eenheden toewijzen.

## Chromebook-compatibiliteit

- De APK wordt gebouwd voor de Android-architecturen die door de gekozen runtime en de geteste Chromebooks worden ondersteund.
- Android-appondersteuning moet op het Chromebook-model en in het schoolbeleid beschikbaar zijn.
- Als de Play Store niet zichtbaar is maar Android-runtime wel actief is, kan directe APK-installatie mogelijk zijn als sideloading niet door de beheerder is geblokkeerd.
- Chromebooks zonder Android-runtime kunnen geen APK uitvoeren. Er bestaat geen algemeen ChromeOS-installatiebestand dat een desktop-Java-runtime buiten Android of Linux kan installeren. Zulke apparaten vallen buiten de eerste Android-route en moeten apart worden onderzocht; Crostini is niet de standaardoplossing.

## Release-eisen

Een officiële HVMC Chromebook-release mag pas worden gepubliceerd wanneer:

- de Android-app herkenbaar als HVMC is gebrand;
- de HVMC-aanmelding en apparaat-/organisatieautorisatie zijn geïntegreerd;
- de app uitsluitend de door het dashboard goedgekeurde centrale modpackrelease gebruikt;
- APK's reproduceerbaar zijn gebouwd en met de officiële HVMC-releasekey zijn ondertekend;
- SHA-256-checksums in dezelfde GitHub Release staan;
- installatie, update en verwijderen zijn getest op minimaal één ARM64- en één x86_64-Chromebook;
- toetsenbord, touchpad/muis, fullscreen, schermrotatie en grafische renderer zijn getest.

## Huidige status

De eerdere Crostini-proef is verwijderd uit de releasepipeline en geldt niet als ChromeOS-ondersteuning. De Android-client en de officiële APK zijn nog in ontwikkeling; er wordt geen niet-geïntegreerde Amethyst-build als HVMC uitgebracht.

## Referenties

- [Amethyst-Android (LGPL-3.0)](https://github.com/AngelAuraMC/Amethyst-Android)
- [Google: Android-apps implementeren op ChromeOS](https://support.google.com/chrome/a/answer/7131624)
- [Google: privé-Android-apps publiceren](https://support.google.com/googleplay/android-developer/answer/9874937)
- [Google: privé-Android-apps toevoegen via de Admin Console](https://knowledge.workspace.google.com/admin/devices/manage-private-android-apps-in-google-play)


## Android-client development

The current Android implementation and preview-build status are tracked in [android/README.md](../android/README.md). The preview APK is built by the GitHub Actions workflow [Chromebook Android preview](../.github/workflows/chromebook-preview.yml). It is a debug-only technical preview and is not approved for school deployment.
