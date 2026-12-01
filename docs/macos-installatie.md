# HVMC installeren op macOS zonder Apple Developer ID

De macOS-downloads van HVMC worden momenteel gebouwd zonder betaald Apple Developer ID-certificaat en zonder Apple-notarisatie. De app krijgt tijdens het bouwen wel een ad-hoc code signature. Dat helpt bij de integriteit van de app-bundel, maar is **geen** Developer ID-handtekening en omzeilt Gatekeeper niet.

## Installatie

1. Download het juiste officiële DMG-bestand:
   - Intel-Mac: `HVMC-macos-intel.dmg`
   - Apple Silicon (M1/M2/M3/M4 en nieuwer): `HVMC-macos-apple-silicon.dmg`
2. Open het DMG-bestand en sleep `HVMC School Launcher.app` naar **Programma's**.
3. Open HVMC vanuit Programma's.
4. Als macOS de app blokkeert, sluit de melding. Klik in Finder met de rechtermuisknop op HVMC in Programma's en kies **Open**. Bevestig de volgende melding met **Open**.
5. Als macOS die optie niet toont, kijk dan direct na de geblokkeerde start bij **Systeeminstellingen → Privacy en beveiliging** of **Open toch** beschikbaar is.

## Belangrijk voor scholen

- Installeer alleen een DMG die via het officiële HVMC-downloadkanaal is verkregen.
- Op door een school beheerde Macs kan beleid van de systeembeheerder het openen van niet-genotariseerde apps blokkeren. In dat geval moet de beheerder HVMC toestaan; de gebruiker kan dit niet altijd zelf oplossen.
- Automatische updates downloaden de release via HTTPS en controleren de SHA-256-checksum. De updater bereidt de nieuwe `.app` eerst in de gebruikersmap voor. Als de map van de geïnstalleerde app niet schrijfbaar is (bijvoorbeeld `/Applications`), vraagt macOS via een beheerdersvenster om toestemming voor het vervangen. Annuleert de gebruiker dit verzoek, dan wordt de update niet toegepast en blijft de bestaande installatie behouden.
- Zonder Developer ID en notarisatie kunnen macOS-waarschuwingen blijven verschijnen. Voor een soepelere schoolbrede uitrol is later een Developer ID-certificaat met notarisatie aanbevolen.

## Wat ad-hoc signing wel en niet doet

Ad-hoc signing (`codesign --sign -`) maakt een lokale code signature, maar identificeert Bendemen/HVMC niet als geverifieerde ontwikkelaar. Het is geen vervanging voor Developer ID signing of Apple-notarisatie.
