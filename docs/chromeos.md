# HVMC op ChromeOS (Intel Chromebook)

HVMC ondersteunt ChromeOS via de officiële Linux-ontwikkelomgeving van ChromeOS: **Linux (Crostini)**. Deze installatie is bedoeld voor Intel/AMD x86_64-Chromebooks. De launcher gebruikt dezelfde centrale HVMC-server, accounts en modpack als Windows, macOS en Linux.

## 1. Linux inschakelen

1. Open ChromeOS **Instellingen**.
2. Ga naar **Geavanceerd → Ontwikkelaars → Linux-ontwikkelomgeving**.
3. Kies **Instellen** en rond de installatie af.
4. Open de app **Terminal**.

Werk Debian en de basispakketten bij:

```bash
sudo apt update
sudo apt full-upgrade -y
sudo apt install -y ca-certificates curl tar
```

Zorg dat Linux voldoende schijfruimte heeft voor Minecraft, de centrale modpack en tijdelijke updates. Geef de Linux-omgeving bij ChromeOS-instellingen zo nodig meer opslagruimte.

## 2. HVMC installeren

Download vanuit de officiële HVMC GitHub-release het bestand **HVMC-chromeos-x64.tar.gz**. Sla het op in **Linux-bestanden**.

Open Terminal en voer uit:

```bash
mkdir -p ~/Downloads/hvmc-chromeos
tar -xzf ~/HVMC-chromeos-x64.tar.gz -C ~/Downloads/hvmc-chromeos
cd ~/Downloads/hvmc-chromeos
chmod +x install.sh
./install.sh
```

De installer:
- controleert of het systeem Linux x86_64 is;
- installeert de benodigde grafische Linux-bibliotheken;
- installeert HVMC in `~/.local/opt/hvmc`;
- maakt een app-snelkoppeling voor het ChromeOS-appmenu.

Na installatie vind je **HVMC School Launcher** in het ChromeOS-appmenu onder Linux-apps. Je kunt de launcher ook starten vanuit Terminal met:

```bash
~/.local/bin/hvmc
```

## 3. Eerste keer starten

1. Start HVMC School Launcher.
2. Voer de organisatie-/pc-autorisatie uit wanneer daarom wordt gevraagd.
3. Meld aan met de Microsoft-account die door HVMC wordt ondersteund.
4. Laat HVMC de centrale modpack synchroniseren.
5. Start Minecraft via de HVMC-knop.

De eerste start kan langer duren omdat Minecraft en de benodigde bestanden nog worden klaargezet.

## 4. Grafische prestaties en beperkingen

- Schakel **Linux-ontwikkelomgeving → GPU-acceleratie** in als jouw Chromebook deze optie aanbiedt.
- Sluit zware Chrome-tabbladen en andere Linux-apps voordat je Minecraft start.
- De daadwerkelijke Minecraft-prestaties hangen af van de Chromebook-GPU, het geheugen en de Crostini-GPU-ondersteuning.
- Sommige Chromebooks of beheerde schoolapparaten blokkeren Linux, GPU-acceleratie of Microsoft-aanmeldvensters. Op zulke apparaten kan de launcher niet zelfstandig die ChromeOS-beperkingen opheffen.
- Deze eerste ChromeOS-release ondersteunt Intel/AMD x86_64. ARM-Chromebooks krijgen pas ondersteuning na een aparte ARM-build en praktijktest.

## Updates en verwijderen

De launcher controleert zelf op door HVMC goedgekeurde updates. Je hoeft de installer niet bij elke update opnieuw uit te voeren.

Verwijderen:

```bash
rm -rf ~/.local/opt/hvmc
rm -f ~/.local/bin/hvmc ~/.local/share/applications/hvmc.desktop
rm -f ~/.local/share/icons/hicolor/scalable/apps/hvmc.svg
```

Je Minecraft-map en HVMC-account-/apparaatinstellingen worden hierbij niet verwijderd.
