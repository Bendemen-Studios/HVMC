// Shared Dutch/English display strings. User data is not translated.
(() => {
  const language = localStorage.getItem('hvmc_language') === 'en' ? 'en' : 'nl';
  const dictionary = new Map(`
HVMC PC-licenties|HVMC PC licenses
Licenties, organisaties, apparaten en accountgebruik.|Licenses, organizations, devices and account usage.
Accountpool|Account pool
Beheerders|Administrators
Mijn profiel|My profile
Vernieuwen|Refresh
Uitloggen|Log out
Licentietegoed|License balance
Een PC-licentie geeft toegang tot de accountpool. Het aantal gelijktijdige spelers hangt af van de beschikbare Minecraft-accounts.|A PC license grants access to the account pool. The number of simultaneous players depends on the available Minecraft accounts.
Leerling uitnodigen|Invite a student
Organisatie|Organization
Licentie uitgeven|Issue license
Activatielink|Activation link
Kopieer link|Copy link
Kopieer code|Copy code
Mail leerling|Email student
Een uitnodiging reserveert één licentie, is 7 dagen geldig en kan één keer worden gebruikt. Verlopen uitnodigingen geven de licentie automatisch vrij.|An invitation reserves one license, is valid for 7 days and can be used once. Expired invitations automatically release the license.
Organisaties|Organizations
Eigen organisatie|Your organization
Organisatie niet beschikbaar|Organization unavailable
Nieuwe organisatie|New organization
Toevoegen|Add
Filter PC's op organisatie|Filter PCs by organization
Alle organisaties|All organizations
Organisatie verwijderen|Delete organization
Filter de PC-lijst op alle organisaties of kies één organisatie. Selecteer een organisatie om deze te verwijderen.|Filter PCs by all organizations or select one. Select an organization to delete it.
PC's|PCs
Laden...|Loading...
Laden…|Loading…
Minecraft-account|Minecraft account
Minecraft-accounts|Minecraft accounts
Microsoft-account|Microsoft account
Alleen-lezen overzicht van de Minecraft-accounts van je eigen organisatie.|Read-only overview of Minecraft accounts assigned to your organization.
Minecraft-accounts konden niet worden geladen.|Could not load Minecraft accounts.
Geen Minecraft-accounts toegewezen.|No Minecraft accounts assigned.
Aantal accounts|Number of accounts
Laatste verbinding|Last connection
Acties|Actions
Naam|Name
Geen|None
Blokkeren|Block
Deblokkeren|Unblock
GEBLOKKEERD|BLOCKED
Intrekken & vrijgeven|Revoke & release
Geen PC's in deze organisatie.|No PCs in this organization.
Uitgeschakeld|Disabled
Niet gekoppeld|Not linked
Bezet|In use
Beschikbaar|Available
Onbeperkt|Unlimited
onbeperkt|unlimited
vrij|available
HVMC PC-licentie|HVMC PC license
Aantal|Quantity
Tegoed aanpassen|Change balance
Intrekken|Revoke
Vul een geheel getal in.|Enter a whole number.
Uitnodiging intrekken en de licentie weer vrijgeven?|Revoke invitation and release the license?
Licentie gereserveerd. Deel de uitnodiging alleen met de bedoelde leerling.|License reserved. Share the invitation only with the intended student.
Gekopieerd.|Copied.
Kopiëren niet beschikbaar; selecteer de code of link handmatig.|Copy unavailable; select the code or link manually.
Selecteer eerst een organisatie.|Select an organization first.
PC-naam|PC name
Fout|Error
API-fout|API error
HVMC · Mijn profiel|HVMC · My profile
Accountgegevens en beveiliging|Account information and security
Terug naar dashboard|Back to dashboard
Accountgegevens|Account information
Profiel laden…|Loading profile…
Wachtwoord-resetmail versturen|Send password reset email
Om je wachtwoord te wijzigen sturen we altijd eerst een resetmail naar het e-mailadres dat aan je account is gekoppeld. Je huidige wachtwoord wordt niet direct aangepast.|To change your password, we first send a reset email to the email address linked to your account. Your current password is not changed immediately.
Wachtwoord vergeten?|Forgot password?
Vul je gebruikersnaam of e-mailadres in. Als het account bestaat en een e-mailadres heeft, ontvang je een resetlink.|Enter your username or email address. If the account exists and has an email address, you will receive a reset link.
Gebruikersnaam of e-mailadres|Username or email address
Resetmail versturen|Send reset email
Terug naar inloggen|Back to login
Nieuw wachtwoord instellen|Set a new password
Kies een nieuw wachtwoord voor je HVMC-account. De resetlink kan maar één keer worden gebruikt.|Choose a new password for your HVMC account. The reset link can only be used once.
Nieuw wachtwoord|New password
Bevestig nieuw wachtwoord|Confirm new password
Wachtwoord opslaan|Save password
HVMC-beheerder|HVMC administrator
Organisatie · alleen lezen|Organization · read-only
Organisatiebeheerder|Organization administrator
Voor dit account is geen reset-e-mailadres ingesteld. Neem contact op met HVMC-beheer.|No reset email address is configured for this account. Contact HVMC support.
Vul je gebruikersnaam of e-mailadres in.|Enter your username or email address.
De wachtwoorden komen niet overeen.|Passwords do not match.
Er ging iets mis.|Something went wrong.
Log opnieuw in.|Log in again.
HVMC PC-licentie activeren|Activate HVMC PC license
Activeer je PC-licentie|Activate your PC license
Open de HVMC Launcher op de computer die je wilt activeren.|Open the HVMC Launcher on the computer you want to activate.
Jouw licentiecode|Your license code
Start de HVMC Launcher op deze PC.|Start the HVMC Launcher on this PC.
Plak de code in het autorisatiescherm.|Paste the code into the authorization screen.
Bevestig de activatie. Je PC is daarna gekoppeld.|Confirm activation. Your PC will then be linked.
De uitnodiging kan maar één keer worden gebruikt. Deel de code niet met anderen.|The invitation can only be used once. Do not share the code.
Heb je de launcher nog niet?|Don't have the launcher yet?
Download de HVMC Launcher|Download the HVMC Launcher
Code gekopieerd. Plak deze in de launcher.|Code copied. Paste it into the launcher.
Selecteer en kopieer de code handmatig.|Select and copy the code manually.
Deze activatielink bevat geen geldige code. Vraag je beheerder om een nieuwe uitnodiging.|This activation link has no valid code. Ask your administrator for a new invitation.
Beheer de centrale Minecraft-accountpool.|Manage the central Minecraft account pool.
Stap 1 — Beheerderslogin|Step 1 — Administrator login
Gebruikersnaam|Username
Wachtwoord|Password
Inloggen|Log in
Stap 2 — E-mailcontrole|Step 2 — Email verification
Kies e-mailadres…|Select email address…
Code sturen|Send code
6-cijferige code|6-digit code
Bevestigen|Confirm
De code is 10 minuten geldig.|The code is valid for 10 minutes.
Centrale Minecraft-accountpool|Central Minecraft account pool
PC-licenties|PC licenses
Versiebeheer & herstel|Version management & recovery
Kies afzonderlijk welke HVMC-component je wilt beheren. Met reset zet je alleen dat onderdeel terug naar de nieuwste geschikte GitHub-versie.|Select the HVMC component to manage. Reset restores only that component to the latest suitable GitHub version.
Versiebeheer|Version management
Centrale modpack|Central modpack
Zoek GitHub-map, Minecraft-versie of changelog…|Search GitHub folder, Minecraft version or changelog…
Minimumleeftijd|Minimum age
Alle leeftijden|Any age
Minstens 1 dag oud|At least 1 day old
Minstens 1 week oud|At least 1 week old
Minstens 1 maand oud|At least 1 month old
Vanaf datum|From date
Toon versies vanaf deze datum|Show versions from this date
Zoeken|Search
Reset naar nieuwste Launcher-versie|Reset to latest Launcher version
Reset naar nieuwste modpack-versie|Reset to latest modpack version
Kies een map uit content/ op de GitHub-hoofdbranch.|Select a folder from content/ on the GitHub main branch.
GitHub modpackversies|GitHub modpack versions
Zoek in releasegeschiedenis…|Search release history…
Geschiedenis vernieuwen|Refresh history
Modpackversiegeschiedenis|Modpack version history
Bijv. HVMC Account 06|E.g. HVMC Account 06
account-06 (optioneel)|account-06 (optional)
Centrale pool|Central pool
Account toevoegen|Add account
Filter accounts op pool of organisatie|Filter accounts by pool or organization
Alle accounts|All accounts
Zoek account, Microsoft-gebruiker of slot…|Search account, Microsoft user or slot…
HVMC Organisatiebeheerders|HVMC Organization administrators
Organisatiebeheerders|Organization administrators
Maak beheerders aan en bepaal of ze mogen wijzigen of alleen mogen meekijken.|Create administrators and choose whether they can make changes or only view.
PC-beheer|PC management
Beheerder toevoegen|Add administrator
Kies organisatie|Select organization
E-mailadres|Email address
Wachtwoord (min. 12 tekens)|Password (min. 12 characters)
Beheerder – pc's beheren|Administrator – manage PCs
Alleen lezen|Read-only
Beheerder aanmaken|Create administrator
Organisatie filter|Organization filter
Maak eerst een organisatie aan.|Create an organization first.
Beheerder|Administrator
Actief|Active
Uitschakelen|Disable
Inschakelen|Enable
Verwijderen|Delete
Nog geen beheerders voor deze organisatie.|No administrators for this organization yet.
Deze organisatiebeheerder verwijderen?|Delete this organization administrator?
Kies een organisatie.|Select an organization.
Organisatiebeheerder aangemaakt.|Organization administrator created.
Er zijn nog geen organisaties.|There are no organizations yet.
Je sessie is verlopen. Log opnieuw in.|Your session has expired. Log in again.
Uitloggen mislukt. Probeer opnieuw.|Logout failed. Try again.
Geen toegang tot deze beheerfunctie.|You do not have access to this management feature.
Deze beheerdersrol heeft alleen leesrechten.|This administrator role has read-only access.
Inloggen mislukt|Login failed
E-mailcontrole kon niet worden gestart.|Could not start email verification.
Kies waar je de eenmalige code wilt ontvangen.|Choose where to receive the one-time code.
Inlogcode verzonden.|Login code sent.
Controleer je mailbox.|Check your inbox.
Code ongeldig.|Invalid code.
De verificatie is gelukt, maar er is geen admin-sessie ontvangen.|Verification succeeded but no administrator session was received.
De nieuwe admin-sessie kon niet worden bevestigd.|Could not verify the new administrator session.
Sessiecontrole tijdelijk niet beschikbaar. Probeer opnieuw in te loggen.|Session verification temporarily unavailable. Try logging in again.
Accountorganisatie|Account organization
Naam wijzigen|Rename
Opnieuw koppelen|Relink
Opnieuw koppelen vereist|Reconnection required
Microsoft koppelen|Link Microsoft
Loskoppelen|Unlink
Geen actieve lease.|No active lease.
Geen accounts gevonden voor dit filter.|No accounts found for this filter.
Geen opmerkingen.|No notes.
Huidige versie|Current version
Huidige versie afdwingen|Enforce current version
Downgrade toegestaan|Downgrade allowed
Downgrade niet toegestaan|Downgrade not allowed
instellen als huidige versie?|set as current version?
Bij een lagere versie wordt downgraden automatisch toegestaan.|Selecting a lower version automatically allows downgrading.
Huidige versie afdwingen? Nieuwere pc’s worden teruggezet naar deze versie.|Enforce the current version? Newer PCs will be rolled back to this version.
Deze release publiceren? Bij een lagere versie wordt downgraden automatisch toegestaan.|Publish this release? Selecting a lower version automatically allows downgrading.
Release gepubliceerd. Downgrade toegestaan.|Release published. Downgrade allowed.
Instellen als huidige versie|Set as current version
Afkeuren|Reject
Legacy: niet geschikt voor automatische updates|Legacy: unsuitable for automatic updates
Geen releases gevonden. Gebruik GitHub ophalen om versies te importeren.|No releases found. Fetch GitHub versions to import them.
Geen geschikte GitHub-mappen gevonden binnen de gekozen filters.|No suitable GitHub folders found for the selected filters.
Microsoft-account succesvol gekoppeld.|Microsoft account linked successfully.
Microsoft-koppeling mislukt.|Microsoft linking failed.
Microsoft-koppeling is verlopen.|Microsoft linking expired.
Release gevalideerd en klaargezet. Deze is nog niet live.|Release validated and staged. It is not live yet.
Deze PC-licentie intrekken en vrijgeven? De leerling verliest toegang, een actieve Minecraft-sessie wordt beëindigd en de licentie komt weer beschikbaar. Opnieuw spelen vereist een nieuwe uitnodiging.|Revoke and release this PC license? The student loses access, an active Minecraft session ends and the license becomes available. Playing again requires a new invitation.
Vul gebruikersnaam en wachtwoord in.|Enter username and password.
Kies een e-mailadres en vul de 6-cijferige code in.|Select an email address and enter the 6-digit code.
Code kon niet worden verzonden.|Could not send code.
BEZET|IN USE
VRIJ|AVAILABLE
UITGESCHAKELD|DISABLED
Nog niet gekoppeld|Not linked
WACHT OP GOEDKEURING|AWAITING APPROVAL
EERDERE VERSIE|PREVIOUS VERSION
AFGEKEURD|REJECTED
Datum onbekend|Unknown date
Geen release notes.|No release notes.
GitHub-versies ophalen…|Fetching GitHub versions…
Zoekresultaten in de volledige releasegeschiedenis.|Search results across the full release history.
Releaseoverzicht bijgewerkt: de 3 nieuwste versies worden getoond. Zoek om oudere versies te vinden.|Release overview updated: displaying the 3 latest versions. Search to find older versions.
Geen geschikte GitHub-versie gevonden.|No suitable GitHub version found.
De opgehaalde versie hoort bij een ander updatekanaal.|The version belongs to a different update channel.
Kies launcher v3.81 of hoger; oudere versies veroorzaken update-lussen.|Select launcher v3.81 or later; older versions cause update loops.
Geen geldig versienummer gevonden.|No valid version number found.
Vul versie en bron in.|Enter version and source.
Deze release goedkeuren en beschikbaar maken voor alle HVMC-launchers?|Approve this release and make it available to all HVMC launchers?
Deze release goedkeuren en beschikbaar maken voor alle HVMC-launchers? Bij een handmatig gekozen launcherversie worden ook nieuwere pc’s teruggezet.|Approve this release for all HVMC launchers? Manually selecting a launcher version also rolls newer PCs back to the selected version.
Release goedgekeurd en gepubliceerd.|Release approved and published.
Deze conceptrelease afkeuren?|Reject this draft release?
Microsoft-koppeling gestart.|Microsoft linking started.
Vul een accountnaam in.|Enter an account name.
Nieuwe accountnaam (zichtbaar in het dashboard)|New account name (visible in the dashboard)
De accountnaam kan niet leeg zijn.|Account name cannot be empty.
Microsoft-koppeling verwijderen?|Remove Microsoft link?
Geef het account eerst vrij.|Release the account first.
Accountslot definitief verwijderen?|Permanently delete account slot?
Alle leases én Microsoft-koppelingen resetten?|Reset all leases and Microsoft links?
`.trim().split('\n').map(line=>line.split('|')));
  const t = value => {
    if(language !== 'en' || typeof value !== 'string') return value;
    const direct=dictionary.get(value.trim());
    if(direct) return value.replace(value.trim(),direct);
    const patterns=[
      [/^(Organisatie|Aangemaakt|Door|Gepubliceerd|GitHub-map|GitHub-release|Lease tot): (.+)$/,(_,a,b)=>({Organisatie:'Organization',Aangemaakt:'Created',Door:'By',Gepubliceerd:'Published','GitHub-map':'GitHub folder','GitHub-release':'GitHub release','Lease tot':'Lease until'}[a])+': '+b],
      [/^(\d+) Minecraft-accounts · (Onbeperkt|\d+) PC-licenties · (\d+) toegewezen · (\d+) gereserveerd · (onbeperkt|\d+ vrij)$/,(_,a,b,c,d,e)=>a+' Minecraft accounts · '+(b==='Onbeperkt'?'Unlimited':b)+' PC licenses · '+c+' assigned · '+d+' reserved · '+(e==='onbeperkt'?'unlimited':e.replace(' vrij',' available'))],
      [/^(\d+) geregistreerde PC(?:'s)? · (\d+) online$/,(_,a,b)=>a+' registered PC'+(a==='1'?'':'s')+' · '+b+' online'],
      [/^(\d+) van (\d+) PC's · (.+) · automatisch bijgewerkt\.$/,(_,a,b,c)=>a+' of '+b+' PCs · '+({'alle organisaties':'all organizations','de centrale pool':'the central pool','de geselecteerde organisatie':'the selected organization'}[c]||c)+' · refreshed automatically.'],
      [/^(\d+) van (\d+) accounts weergegeven\.$/,(_,a,b)=>a+' of '+b+' accounts displayed.'],
      [/^(\d+) (vrij|bezet|gekoppeld|weergegeven)$/,(_,a,b)=>a+' '+({vrij:'available',bezet:'in use',gekoppeld:'linked',weergegeven:'displayed'}[b])],
      [/^Uitnodiging #(\d+) · geldig tot (.+)$/,(_,a,b)=>'Invitation #'+a+' · valid until '+b],
      [/^geldig tot (.+)$/,(_,a)=>'valid until '+a],
      [/^Alle organisaties \((\d+)\)$/,(_,a)=>'All organizations ('+a+')'],
      [/^Centrale pool \((\d+) PC(?:s)?\)$/,(_,a)=>'Central pool ('+a+' PC'+(a==='1'?'':'s')+')'],
      [/^(\d+) GitHub-versies gevonden\. (.+)$/,(_,a,b)=>a+' GitHub versions found. '+(b.startsWith('Zoekresultaten')?'All search results are displayed.':'Showing the 3 latest versions by default; search for older versions.')],
      [/^Geen updates gevonden voor modpack (.+)\.$/,(_,a)=>'No updates found for modpack '+a+'.']
    ];
    for(const [pattern,replace] of patterns)if(pattern.test(value))return value.replace(pattern,replace);
    return value;
  };
  const logout=async()=>{try{await window.HvmcAdminSession.logout()}catch{alert(t('Uitloggen mislukt. Probeer opnieuw.'))}};
  window.HvmcI18n={language,locale:language==='en'?'en-GB':'nl-NL',t,logout};
  document.documentElement.lang=language;
  // Translate only known interface strings (never arbitrary content or inputs).
  function translate(root) {
    if(language!=='en')return;
    if(root.nodeType===3){
      const parent=root.parentElement;
      if(!parent||parent.closest('script,style,[translate="no"]'))return;
      const translated=t(root.nodeValue);
      if(translated!==root.nodeValue)root.nodeValue=translated;
      return;
    }
    if(root.nodeType!==1||root.closest('script,style,[translate="no"]'))return;
    for(const attr of ['placeholder','aria-label','title']){
      if(root.hasAttribute(attr)){const original=root.getAttribute(attr),translated=t(original);if(original!==translated)root.setAttribute(attr,translated);}
    }
    for(const child of root.childNodes)translate(child);
  }
  // Explicit language buttons on all pages, including login and activation.
  const container=document.createElement('div');
  container.style.cssText='display:flex;justify-content:flex-end;align-items:center;gap:8px;max-width:1400px;margin:12px auto 0;padding:0 20px;';
  container.setAttribute('translate','no');
  const label=document.createElement('span');
  label.textContent=language==='en'?'Language':'Taal';
  label.style.cssText='font-size:13px;font-weight:600;color:#68716a;';
  container.append(label);
  const group=document.createElement('div');
  group.setAttribute('role','group');
  group.setAttribute('aria-label','Language / Taal');
  group.style.cssText='display:inline-flex;gap:3px;padding:3px;border:1px solid #dfd8c8;border-radius:10px;background:#fff;';
  for(const [code,name] of [['nl','Nederlands'],['en','English']]){
    const button=document.createElement('button');
    button.type='button';
    button.textContent=name;
    button.setAttribute('lang',code);
    button.setAttribute('aria-pressed',String(language===code));
    button.style.cssText='margin:0;width:auto;min-width:0;min-height:36px;border:0;border-radius:7px;padding:7px 10px;font:inherit;font-size:13px;font-weight:600;cursor:pointer;background:'+(language===code?'#d7a62f':'transparent')+';color:#20251f;';
    button.onclick=()=>{
      if(code===language)return;
      localStorage.setItem('hvmc_language',code);
      const activationCode=document.querySelector('#invitation #code')?.value;
      if(activationCode&&/^[A-Z0-9]{10}$/.test(activationCode))
        history.replaceState(null,'',location.pathname+location.search+'#'+activationCode);
      location.reload();
    };
    group.append(button);
  }
  container.append(group);document.body.prepend(container);
  translate(document.documentElement);
  if(language==='en'){
    new MutationObserver(records=>{
      for(const record of records){
        if(record.type==='characterData'||record.type==='attributes')translate(record.target);
        else for(const node of record.addedNodes)translate(node);
      }
    }).observe(document.documentElement,{subtree:true,childList:true,characterData:true,attributes:true,attributeFilter:['placeholder','aria-label','title']});
    for(const name of ['alert','confirm','prompt']){
      const original=window[name].bind(window);
      window[name]=(message,...args)=>original(t(message),...args);
    }
  }
})();
