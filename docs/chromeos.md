# HVMC ChromeOS, Android en iOS

## ChromeOS Java-launcher
Op x86_64 Chromebooks met een door school toegestane Linux-omgeving (Crostini) is de echte desktop-Java-launcher beschikbaar. Het releasebestand is `HVMC-chromeos-x86_64.AppImage`, met bijbehorende SHA-256-checksum. Open het bestand vanuit de Linux-container met `--appimage-extract-and-run` (werkt ook zonder FUSE). Het meegeleverde script `HVMC-ChromeOS-install.sh` haalt alleen de centraal geselecteerde versie op, controleert SHA-256 en maakt een snelkoppeling. Voer het nooit met sudo uit. Linux moet ingeschakeld zijn; geschikte CPU/GPU, Java en Minecraft-compatibiliteit moeten op het apparaat worden getest.

De bestaande native update-agent wordt per gebruikersinstallatie geregistreerd; deze kiest het ChromeOS-asset, downloadt op de achtergrond, wacht op afsluiting en start opnieuw zonder FUSE. Een systemd-user service is de voorkeursroute; zonder werkende user-service draait de agent in de huidige aanmelding. De launcher bewaart client-ID en token buiten het installatiebestand.

## Onafhankelijke native mobiele apps
- **ChromeOS APK:** `nl.hvmc.chromeos`, ontworpen voor toetsenbord, muis en touch, afzonderlijke registratie.
- **Android APK:** `nl.hvmc.android`, voor telefoons en tablets.
- **iOS/iPadOS:** `nl.hvmc.ios`, SwiftUI, iOS 16+.

De apps ondersteunen Nederlandse/Engelse bediening, het activeren van een bestaande HVMC-apparaatlicentie, statuscontrole en het openen van een afzonderlijk geïnstalleerde officiële Minecraft Bedrock-app. Er wordt bewust geen Minecraft-lease aangevraagd of token aan Bedrock doorgegeven: de mobiele apps kunnen de officiële game niet automatisch met een geleend Java-account aanmelden, en kunnen buiten zichzelf geen toegang afdwingen of een game afsluiten. Voor het spelen is de eigen Bedrock-licentie en Microsoft-account vereist. De Linux-route blijft de route voor de daadwerkelijke Java-accountpool op ChromeOS. Er is geen Java-runtime in deze APK/IPA geïntegreerd; de eerdere Amethyst-preview is geen productiebuild en wordt niet vervangen of als nieuwe mobiele runtime voorgesteld.

Mobiele registraties gebruiken dezelfde apparaatlicentie-API en kosten een beschikbare licentie; er is geen database-migratie. Android bewaart het token met Android Keystore, iOS in Keychain. Geblokkeerde apparaten kunnen in de app niet via de speelknop Minecraft openen, maar het OS kan de externe app rechtstreeks starten.

## Updates en distributie
- ChromeOS APK en Android: gepubliceerde, ondertekende APK per app-ID; periodieke updatecontrole via JobScheduler (indien toegestaan), melding en download met SHA-256, verificatie van package-ID, versie en ondertekeningscertificaat. Installeren via de Android-installatiedialoog. Geen bypass van beheerdersbeleid en geen in-place downgrade. Schoolbeheer kan updates distribueren via een ondersteund MDM/Managed Google Play proces; deze sideloadvariant is niet automatisch geschikt voor Play-publicatie.
- iOS: centrale versie-indicatie, update via App Store/TestFlight of MDM. Geen eigen stille installer. De workflow compileert een **ongesigneerde simulator-app**; voor echte iPhone-installatie zijn Apple Developer-signing, provisioning en een distributiekanaal nodig.
- Android signing: stel in GitHub Actions de secrets `HVMC_ANDROID_KEYSTORE_BASE64`, `HVMC_ANDROID_STORE_PASSWORD`, `HVMC_ANDROID_KEY_ALIAS`, `HVMC_ANDROID_KEY_PASSWORD` in. Houd dezelfde sleutel voor alle updates; zonder deze secrets worden alleen preview-artifacts met een afzonderlijke *.preview app-ID gebouwd. Er wordt nooit een debug-APK als productie-update gepubliceerd.
- De mobiele variant heeft geen compatibiliteitsbelofte voor de oude, afzonderlijke preview APK; installeer de nieuwe variant en registreer zo nodig een licentie via de beheerder.

Workflow: `.github/workflows/mobile-release.yml`. De releaseworkflow maakt afzonderlijke mobiele assets en de ChromeOS AppImage. App Store/Google Play publicatie en apparaatpraktijktests zijn niet automatisch uitgevoerd.
