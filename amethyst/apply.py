"""Apply the HVMC overlay to the exact pinned upstream source checkout."""
import argparse, pathlib, re, shutil
ROOT=pathlib.Path(__file__).resolve().parents[1]
p=argparse.ArgumentParser()
p.add_argument('platform',choices=['android','chromeos','ios'])
p.add_argument('source',type=pathlib.Path)
p.add_argument('--version',required=True)
a=p.parse_args()
assert re.fullmatch(r'[0-9]{1,4}\.[0-9]{1,3}',a.version)
s=a.source
def edit(path, old, new, count=1):
    f=s/path
    t=f.read_text()
    if t.count(old)!=count: raise SystemExit(f'Unexpected upstream anchor: {path}: {old[:90]} ({t.count(old)})')
    f.write_text(t.replace(old,new))
def write(path,content):
    f=s/path;f.parent.mkdir(parents=True,exist_ok=True);f.write_text(content)
if a.platform!='ios':
    base=pathlib.Path('app_pojavlauncher')
    java=base/'src/main/java/net/kdt/pojavlaunch'
    src=ROOT/'mobile-android/app/src/main/java/nl/hvmc/mobile'
    for name in ['Api','DeviceVault','UpdateAgent','UpdateJob']:
        t=(src/(name+'.java')).read_text().replace('package nl.hvmc.mobile;', 'package net.kdt.pojavlaunch;')
        if name=='Api': t=t.replace('c.setReadTimeout(12000)', 'c.setReadTimeout(path.endsWith("/acquire") ? 95000 : 8000)')
        if name=='UpdateAgent': t=t.replace('250_000_000L','1_000_000_000L')
        if name=='UpdateJob': t=t.replace('MainActivity.class','LauncherActivity.class')
        write(java/(name+'.java'),t)
    write(java/'HvmcRuntime.java',(ROOT/'amethyst/android/HvmcRuntime.java').read_text())
    gradle=base/'build.gradle'
    app='nl.hvmc.android' if a.platform=='android' else 'nl.hvmc.chromeos'
    platform='Android' if a.platform=='android' else 'ChromeOS'
    asset='HVMC-'+platform+'.apk'
    major,minor=map(int,a.version.split('.'))
    edit(gradle,'applicationId "org.angelauramc.amethyst"',f'applicationId "{app}"')
    edit(gradle,'versionCode 10000000',f'versionCode {major*100000+minor*100}')
    edit(gradle,'versionName getVersionName()',f'versionName "{a.version}"\n        buildConfigField "String", "PLATFORM_NAME", \'"{platform}"\'\n        buildConfigField "String", "RELEASE_ASSET", \'"{asset}"\'')
    edit(gradle,'minSdkVersion 21','minSdkVersion 26')
    edit(gradle,"JavaVersion.VERSION_1_8","JavaVersion.VERSION_17",2)
    # The current Android SDK exposes CriticalNative in its Java system
    # module. Amethyst's pre-API-34 dummy annotation duplicates that package
    # with Java 17 module checks. Use the platform annotation instead.
    critical=s/base/'src/main/java/dalvik/annotation/optimization/CriticalNative.java'
    if not critical.is_file() or 'public @interface CriticalNative' not in critical.read_text():
        raise SystemExit('Unexpected upstream CriticalNative compatibility stub')
    critical.unlink()
    edit(gradle,"applicationIdSuffix '.debug'","applicationIdSuffix '.preview'")
    f=s/gradle;t=f.read_text().replace('org.angelauramc.amethyst.debug',app+'.preview').replace('org.angelauramc.amethyst.scoped',app+'.scoped').replace("'org.angelauramc.amethyst'",repr(app)).replace('"Amethyst (Debug)"','"HVMC (Amethyst Preview)"').replace('"Amethyst"','"HVMC (Amethyst)"')
    t=t.replace('storeFile file("aamc_upload.jks")','storeFile file(System.getenv("HVMC_ANDROID_KEYSTORE") ?: "aamc_upload.jks")').replace('keyAlias "android_github_release"','keyAlias System.getenv("HVMC_ANDROID_KEY_ALIAS") ?: "android_github_release"')
    t=t.replace('storePassword System.getenv("GPLAY_KEYSTORE_PASSWORD")','storePassword System.getenv("HVMC_ANDROID_STORE_PASSWORD") ?: System.getenv("GPLAY_KEYSTORE_PASSWORD")',1).replace('keyPassword System.getenv("GPLAY_KEYSTORE_PASSWORD")','keyPassword System.getenv("HVMC_ANDROID_KEY_PASSWORD") ?: System.getenv("GPLAY_KEYSTORE_PASSWORD")',1)
    f.write_text(t)
    manifest=base/'src/main/AndroidManifest.xml'
    edit(manifest,'<uses-permission android:name="android.permission.INTERNET" />','''<uses-permission android:name="android.permission.INTERNET" />
    <uses-permission android:name="android.permission.RECEIVE_BOOT_COMPLETED" />
    <uses-permission android:name="android.permission.REQUEST_INSTALL_PACKAGES" />''')
    edit(manifest,'android:allowBackup="true"','android:allowBackup="false"')
    edit(manifest,'<service android:name=".services.ProgressService"','''<provider android:name="androidx.core.content.FileProvider" android:authorities="${applicationId}.updates" android:exported="false" android:grantUriPermissions="true">
            <meta-data android:name="android.support.FILE_PROVIDER_PATHS" android:resource="@xml/hvmc_update_paths" />
        </provider>
        <service android:name=".UpdateJob" android:permission="android.permission.BIND_JOB_SERVICE" android:exported="true"/>
        <service android:name=".services.ProgressService"''')
    write(base/'src/main/res/xml/hvmc_update_paths.xml',(ROOT/'mobile-android/app/src/main/res/xml/update_paths.xml').read_text())
    edit(java/'LauncherActivity.java','if(mAccountSpinner.getSelectedAccount() == null){\n            Toast.makeText(this, R.string.no_saved_accounts, Toast.LENGTH_LONG).show();\n            ExtraCore.setValue(ExtraConstants.SELECT_AUTH_METHOD, true);\n            return false;\n        }','if (!HvmcRuntime.registered(this)) return false;')
    edit(java/'LauncherActivity.java','mAccountSpinner.getSelectedAccount().isLocal() || !isOnline(this)','!isOnline(this)')
    edit(java/'LauncherActivity.java','if (mAccountSpinner.getSelectedAccount().isDemo()) {','if (false) {')
    edit(java/'LauncherActivity.java','Tools.swapFragment(this, SelectAuthFragment.class, SelectAuthFragment.TAG, null);','HvmcRuntime.activate(this);')
    edit(java/'LauncherActivity.java','mAccountSpinner = findViewById(R.id.account_spinner);','mAccountSpinner = findViewById(R.id.account_spinner);\n        mAccountSpinner.setVisibility(android.view.View.GONE);')
    edit(java/'LauncherActivity.java','checkNotificationPermission();','checkNotificationPermission();\n        HvmcRuntime.start(this);',1)
    edit(java/'MainActivity.java','MinecraftAccount minecraftAccount = PojavProfile.getCurrentProfileContent(this, null);','try (HvmcRuntime.Lease hvmcLease = new HvmcRuntime.Lease(this)) {\n        MinecraftAccount minecraftAccount = hvmcLease.account;')
    edit(java/'MainActivity.java','Tools.launchMinecraft(this, minecraftAccount, minecraftProfile, versionId, requiredJavaVersion);','Tools.launchMinecraft(this, minecraftAccount, minecraftProfile, versionId, requiredJavaVersion);\n        }')
    edit(java/'tasks/MinecraftDownloader.java','isLocalProfile = Tools.isLocalProfile(activity);','isLocalProfile = false; // HVMC lease is acquired in the separate game process.')
    edit(java/'utils/JREUtils.java','Logger.appendToLog(currStr);','Logger.appendToLog(net.kdt.pojavlaunch.HvmcRuntime.redact(currStr));')
    edit(java/'utils/JREUtils.java','System.out.println(JVMArgs);','System.out.println("HVMC: JVM arguments omitted (credentials)");')
    # Upstream kills its JVM process before MainActivity's finally block can run.
    # Return the borrowed account synchronously after the JVM actually exits.
    edit(java/'utils/JREUtils.java','final int exitCode = VMLauncher.launchJVM(userArgs.toArray(new String[0]));','final int exitCode = VMLauncher.launchJVM(userArgs.toArray(new String[0]));\n        net.kdt.pojavlaunch.HvmcRuntime.releaseActiveLease();')
    # No account secret may be accidentally saved via upstream account storage.
    edit(java/'value/MinecraftAccount.java','Tools.write(outPath, Tools.GLOBAL_GSON.toJson(this));','throwIfHvmcLease();\n        Tools.write(outPath, Tools.GLOBAL_GSON.toJson(this));')
    edit(java/'value/MinecraftAccount.java','public String save(String outPath)','private void throwIfHvmcLease() throws IOException { if (isMicrosoft && "0".equals(msaRefreshToken)) throw new IOException("HVMC leased account cannot be saved"); }\n\n    public String save(String outPath)')
else:
    from ios_overlay import apply_ios
    apply_ios(s,ROOT,a.version,edit,write)
