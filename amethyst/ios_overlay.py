def apply_ios(s,root,version,edit,write):
    from pathlib import Path
    native=Path('Natives')
    for f in ('HVMCLease.h','HVMCLease.m'):
        write(native/f,(root/'amethyst/ios'/f).read_text())
    edit(native/'CMakeLists.txt','  JavaLauncher.m','  JavaLauncher.m\n  HVMCLease.m')
    edit(native/'CMakeLists.txt','  "-framework AuthenticationServices"','  "-framework AuthenticationServices"\n  "-framework Security"')
    nav=native/'LauncherNavigationController.m'
    edit(nav,'#import "LauncherNavigationController.h"','#import "LauncherNavigationController.h"\n#import "HVMCLease.h"')
    edit(nav,'if ([BaseAuthenticator.current isKindOfClass:MicrosoftAuthenticator.class]) {','HVMCCheckUpdate(self);\n    if (NO) {')
    edit(nav,'''    if (BaseAuthenticator.current == nil) {
        // Present the account selector if none selected
        UIViewController *view = [(UINavigationController *)self.splitViewController.viewControllers[0]
        viewControllers][0];
        [view performSelector:@selector(selectAccount:) withObject:sender];
        return;
    }''','''    if (!HVMCActive()) {
        HVMCPrepare(self, ^{ [self launchMinecraft:sender]; });
        return;
    }''')
    edit(nav,'[weakSelf setInteractionEnabled:YES forDownloading:YES];','HVMCRelease();\n                [weakSelf setInteractionEnabled:YES forDownloading:YES];',2)
    menu=native/'LauncherMenuViewController.m'
    edit(menu,'#import "AccountListViewController.h"','#import "AccountListViewController.h"\n#import "HVMCLease.h"')
    edit(menu,'- (void)selectAccount:(UIButton *)sender {','- (void)selectAccount:(UIButton *)sender {\n    HVMCActivate(self);\n    return;')
    auth=native/'authenticator/BaseAuthenticator.m'
    edit(auth,'[self loadSavedName:getPrefObject(@"internal.selected_account")];','// HVMC: personal accounts are not loaded.')
    jni=native/'authenticator/MinecraftAccountJNI.m'
    edit(jni,'NSString *accessToken = [NSClassFromString(@"MicrosoftAuthenticator") tokenDataOfProfile:@(xuidC)][@"accessToken"];','const char *hvmcToken = getenv("HVMC_MC_ACCESS_TOKEN");\n    if (!hvmcToken || !*hvmcToken) abort();\n    NSString *accessToken = @(hvmcToken);')
    edit(jni,'#include "jni.h"','#include "jni.h"\n#include <stdlib.h>')
    launcher=native/'JavaLauncher.m'
    edit(launcher,'#import "JavaLauncher.h"','#import "JavaLauncher.h"\n#import "HVMCLease.h"')
    edit(launcher,'int launchJVM(NSString *username, id launchTarget, int width, int height, int minVersion) {','int launchJVM(NSString *username, id launchTarget, int width, int height, int minVersion) {\n    if ([launchTarget isKindOfClass:NSDictionary.class] && !HVMCActive()) return -1;')
    surface=native/'SurfaceViewController.m'
    edit(surface,'#import "authenticator/BaseAuthenticator.h"','#import "authenticator/BaseAuthenticator.h"\n#import "HVMCLease.h"')
    edit(surface,'            minVersion\n        );','            minVersion\n        );\n        HVMCReleaseCompletedGame();')
    # Upstream packaging must retain Amethyst attribution; use HVMC version for update checks.
    edit('Makefile','VERSION     := 1.0','VERSION     := '+version)
    # Match the existing HVMC iOS package ID and the selected version.
    import plistlib
    f=s/'Natives/Info.plist'
    d=plistlib.loads(f.read_bytes())
    if d.get('CFBundleIdentifier')!='org.angelauramc.amethyst':
        raise SystemExit('Unexpected upstream iOS bundle identifier')
    d['CFBundleIdentifier']='nl.hvmc.ios'
    d['CFBundleDisplayName']='HVMC (Amethyst)'
    d['CFBundleShortVersionString']=version
    d['CFBundleVersion']=str(int(version.split('.')[0])*100000+int(version.split('.')[1])*100)
    f.write_bytes(plistlib.dumps(d))
    edit('Makefile','$(TEAMID).org.angelauramc.amethyst','$(TEAMID).nl.hvmc.ios')
