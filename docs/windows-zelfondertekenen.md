# Zelfondertekende Windows-releases voor HVMC

HVMC kan Windows-releases automatisch ondertekenen met een eigen zelfondertekend code-signingcertificaat. Hiervoor is geen betaald certificaat nodig. Windows vertrouwt dit certificaat echter niet standaard en een zelfondertekend certificaat bouwt geen Microsoft SmartScreen-reputatie op.

## 1. Maak het certificaat op een vertrouwde Windows-pc

Open PowerShell:

```powershell
$cert = New-SelfSignedCertificate `
  -Subject "CN=Bendemen Studios" `
  -Type CodeSigningCert `
  -CertStoreLocation "Cert:\CurrentUser\My" `
  -KeyAlgorithm RSA `
  -KeyLength 3072 `
  -HashAlgorithm SHA256 `
  -NotAfter (Get-Date).AddYears(3)

$password = Read-Host "Certificaatwachtwoord" -AsSecureString
Export-PfxCertificate -Cert $cert -FilePath ".\HVMC-CodeSigning.pfx" -Password $password
Export-Certificate -Cert $cert -FilePath ".\HVMC-CodeSigning.cer"
```

Bewaar de PFX en het wachtwoord veilig en maak een offline back-up. De PFX bevat de privésleutel. **Upload de PFX nooit naar Git, commits, releases of issues.** De CER bevat alleen de publieke sleutel.

## 2. Voeg GitHub Actions secrets toe

Open Bendemen-Studios/HVMC op GitHub en ga naar **Settings → Secrets and variables → Actions → New repository secret**. Maak deze twee secrets aan:

- `WINDOWS_SIGNING_PFX_BASE64`: de volledige Base64-tekst van het PFX-bestand.
- `WINDOWS_SIGNING_PASSWORD`: het wachtwoord waarmee de PFX is geëxporteerd.

Genereer de Base64-tekst lokaal in PowerShell:

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes(".\HVMC-CodeSigning.pfx")) | Set-Clipboard
```

Plak de gekopieerde tekst als waarde van `WINDOWS_SIGNING_PFX_BASE64` en voeg het PFX-wachtwoord als tweede secret toe. Deel deze waarden nooit in chat, issues of commits.

## 3. Wat de releaseworkflow doet

Als beide secrets zijn ingesteld, ondertekent GitHub Actions `HVMC-windows-x64.exe` met SHA-256, voegt een RFC 3161-tijdstempel toe en controleert de handtekening voordat het bestand als artifact wordt geüpload. De release-checksum wordt daarna over het ondertekende bestand berekend.

Ontbreken de secrets, dan bouwt de workflow nog steeds een Windows-bestand, maar waarschuwt hij dat dit bestand niet is ondertekend. Stel de secrets dus in voordat je een release maakt die ondertekend moet zijn.

## 4. Vertrouwen op schoolcomputers

Om Windows de zelfondertekende uitgever te laten vertrouwen, moet de beheerder het publieke bestand `HVMC-CodeSigning.cer` gecontroleerd uitrollen naar de juiste certificaatarchieven, doorgaans **Trusted Root Certification Authorities** en **Trusted Publishers**. Gebruik bijvoorbeeld Group Policy of Intune en test eerst op een beperkte groep apparaten.

Een zelfondertekende uitgever kan na correcte uitrol als vertrouwd worden herkend, maar levert geen automatische SmartScreen-reputatie op. Bescherm de PFX en privésleutel zorgvuldig.

## 5. Verifiëren

```powershell
signtool verify /pa /v .\HVMC-windows-x64.exe
Get-AuthenticodeSignature .\HVMC-windows-x64.exe | Format-List Status,StatusMessage,SignerCertificate
```