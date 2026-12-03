# HVMC ChromeOS/Android

## Doel

HVMC krijgt één Android-appbuild die bedoeld is voor zowel Chromebooks met Android-appondersteuning als compatibele Android-telefoons en -tablets. De bestaande Avalonia-desktoplauncher wordt niet via Crostini verpakt.

De technische basis is [AngelAuraMC/Amethyst-Android](https://github.com/AngelAuraMC/Amethyst-Android), een Android-launcher/runtime voor Minecraft Java. Daardoor is de Android-build technisch ook geschikt voor telefoons; het is geen aparte native Android-versie van de Avalonia-desktoplauncher. De daadwerkelijke werking hangt af van Android-versie, CPU-architectuur, geheugen, GPU/driver, Minecraft-versie en invoermethode. Niet ieder Android-apparaat kan Minecraft Java goed draaien.

## Releasebestand

De workflow bouwt een experimentele APK met de naam `HVMC-ChromeOS-Android-Preview.apk` en een SHA-256-checksum. Deze wordt aan dezelfde GitHub Release toegevoegd als de andere platformbestanden.

**Let op:** dit is een debug-preview, geen productie-uitgave. De build is bedoeld om installatie en technische compatibiliteit te testen. Hij is nog niet geschikt om breed via scholen uit te rollen.

## ChromeOS

- Werkt alleen op Chromebooks waarop de Android-runtime beschikbaar en door het schoolbeleid toegestaan is.
- Rechtstreekse APK-installatie kan alleen als het apparaatbeleid sideloading toestaat.
- Managed Google Play vereist een afzonderlijke publicatie als private app en de juiste ondertekening.
- Chromebooks zonder Android-runtime kunnen deze APK niet uitvoeren; daarvoor is een aparte ChromeOS/Linux-route nodig.

## Android-telefoons en -tablets

- Dezelfde APK kan op compatibele Android-telefoons en -tablets worden geïnstalleerd.
- De ervaring is primair ontworpen voor Minecraft Java en kan op telefoons bediening via touch vereisen.
- Prestaties verschillen sterk per apparaat. Een moderne 64-bit ARM-telefoon met voldoende geheugen en geschikte grafische drivers is de beste uitgangspositie.
- Publicatie in Google Play/Managed Google Play is niet automatisch geregeld door het uploaden van de APK naar GitHub.

## Productie-eisen

Voor een officiële productie-uitgave moeten we nog:
- de Android-app op echte ARM64- en x86_64-Chromebooks testen;
- de app op meerdere Android-telefoons testen, inclusief touchbediening;
- organisatie-/apparaatregistratie en accountpool end-to-end valideren;
- centrale modpackselectie en goedgekeurde updates testen;
- een officiële releasekey en productie-distributie via Managed Google Play configureren;
- toetsenbord, muis, controller, fullscreen, schermrotatie en grafische renderer testen.

## Huidige status

De workflow publiceert de APK als **Preview**. Dit maakt het bestand beschikbaar om te testen, maar bewijst nog niet dat alle Chromebooks en Android-telefoons ondersteund zijn. De desktop-builds voor Windows, macOS en Linux worden onafhankelijk gepubliceerd; een mislukte macOS-build blokkeert de andere platformassets niet.

## Referenties

- [Amethyst-Android](https://github.com/AngelAuraMC/Amethyst-Android)
- [Google: Android-apps implementeren op ChromeOS](https://support.google.com/chrome/a/answer/7131624)
- [Google: privé-Android-apps publiceren](https://support.google.com/googleplay/android-developer/answer/9874937)
- [Google: privé-Android-apps toevoegen via de Admin Console](https://knowledge.workspace.google.com/admin/devices/manage-private-android-apps-in-google-play)
