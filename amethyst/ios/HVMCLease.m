#import "HVMCLease.h"
#import "authenticator/BaseAuthenticator.h"
#import <Security/Security.h>
#import <CommonCrypto/CommonDigest.h>
#import <stdlib.h>
#import <unistd.h>
#import <mach/mach_time.h>
static NSString *leaseId, *deviceId, *deviceToken, *metadataPath;
static NSTimeInterval deadline;
static BOOL preparing, updating, releasing;
static dispatch_source_t pulse, watchdog;
// Continuous monotonic clock includes time spent asleep and cannot jump with wall-clock changes.
static NSTimeInterval leaseNow(void) {
    static mach_timebase_info_data_t info;
    static dispatch_once_t once;
    dispatch_once(&once, ^{ mach_timebase_info(&info); });
    return (double)mach_continuous_time() * info.numer / info.denom / NSEC_PER_SEC;
}
static NSTimeInterval leaseDuration(NSDictionary *response) {
    id raw=response[@"leaseTtlSeconds"];
    NSInteger ttl=[raw isKindOfClass:NSNumber.class] ? [raw integerValue] : 15;
    return MAX(15,MIN(60,ttl))-2;
}
static NSString *tr(NSString *nl, NSString *en) {
    return [[NSLocale preferredLanguages].firstObject hasPrefix:@"nl"] ? nl : en;
}
static NSMutableDictionary *query(NSString *name) {
    return [@{(__bridge id)kSecClass:(__bridge id)kSecClassGenericPassword,
        (__bridge id)kSecAttrService:@"nl.hvmc.ios.device",(__bridge id)kSecAttrAccount:name} mutableCopy];
}
static NSString *readKey(NSString *name) {
    NSMutableDictionary *q=query(name);q[(__bridge id)kSecReturnData]=@YES;
    CFTypeRef data=NULL;
    if(SecItemCopyMatching((__bridge CFDictionaryRef)q,&data)!=errSecSuccess)return nil;
    return [[NSString alloc] initWithData:CFBridgingRelease(data) encoding:NSUTF8StringEncoding];
}
static BOOL saveKey(NSString *name, NSString *value) {
    NSMutableDictionary *q=query(name); NSData *data=[value dataUsingEncoding:NSUTF8StringEncoding];
    OSStatus status=SecItemUpdate((__bridge CFDictionaryRef)q,(__bridge CFDictionaryRef)@{(__bridge id)kSecValueData:data});
    if(status==errSecItemNotFound){
        q[(__bridge id)kSecValueData]=data;
        q[(__bridge id)kSecAttrAccessible]=(__bridge id)kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly;
        status=SecItemAdd((__bridge CFDictionaryRef)q,NULL);
    }
    return status==errSecSuccess;
}
static NSString *identity(void) {
    NSString *idValue=readKey(@"id");
    if(!idValue){idValue=NSUUID.UUID.UUIDString;if(!saveKey(@"id",idValue))return nil;}
    return idValue;
}
@interface HVMCNoRedirect : NSObject<NSURLSessionTaskDelegate>
@end
@implementation HVMCNoRedirect
-(void)URLSession:(NSURLSession *)session task:(NSURLSessionTask *)task willPerformHTTPRedirection:(NSHTTPURLResponse *)response newRequest:(NSURLRequest *)request completionHandler:(void (^)(NSURLRequest *))completionHandler {completionHandler(nil);}
@end
static NSDictionary *request(NSString *path,NSString *token,NSDictionary *body,NSInteger *code) {
    NSMutableURLRequest *r=[NSMutableURLRequest requestWithURL:[NSURL URLWithString:[@"https://accounts.hvmc.nl" stringByAppendingString:path]] cachePolicy:NSURLRequestReloadIgnoringLocalCacheData timeoutInterval:body && [path hasSuffix:@"/acquire"]?95:8];
    if(token)[r setValue:token forHTTPHeaderField:@"x-hvmc-device-token"];
    if(body){r.HTTPMethod=@"POST";[r setValue:@"application/json" forHTTPHeaderField:@"Content-Type"];r.HTTPBody=[NSJSONSerialization dataWithJSONObject:body options:0 error:nil];}
    NSURLSession *session=[NSURLSession sessionWithConfiguration:NSURLSessionConfiguration.ephemeralSessionConfiguration delegate:[HVMCNoRedirect new] delegateQueue:nil];
    dispatch_semaphore_t sem=dispatch_semaphore_create(0);
    __block NSDictionary *result=nil;__block NSInteger status=0;
    NSURLSessionDataTask *task=[session dataTaskWithRequest:r completionHandler:^(NSData *data, NSURLResponse *response, NSError *error){
        if(!error&&[response isKindOfClass:NSHTTPURLResponse.class]){
            status=((NSHTTPURLResponse *)response).statusCode;
            if(data.length>0&&data.length<262144){id json=[NSJSONSerialization JSONObjectWithData:data options:0 error:nil];if([json isKindOfClass:NSDictionary.class])result=json;}
        }
        dispatch_semaphore_signal(sem);
    }];
    [task resume];
    if(dispatch_semaphore_wait(sem,dispatch_time(DISPATCH_TIME_NOW,(int64_t)((r.timeoutInterval+2)*NSEC_PER_SEC)))){[task cancel];[session invalidateAndCancel];*code=0;return nil;}
    [session finishTasksAndInvalidate];*code=status;return result;
}
static void alert(UIViewController *vc,NSString *message){
    dispatch_async(dispatch_get_main_queue(),^{if(vc.presentedViewController)return;UIAlertController *a=[UIAlertController alertControllerWithTitle:@"HVMC" message:message preferredStyle:UIAlertControllerStyleAlert];[a addAction:[UIAlertAction actionWithTitle:@"OK" style:UIAlertActionStyleDefault handler:nil]];[vc presentViewController:a animated:YES completion:nil];});
}
void HVMCActivate(UIViewController *vc){
    if(preparing||HVMCActive())return;
    @synchronized(NSProcessInfo.processInfo){if(releasing||leaseId)return;}
    UIAlertController *a=[UIAlertController alertControllerWithTitle:tr(@"Licentie activeren",@"Activate licence") message:tr(@"Voer de code of uitnodigingslink in.",@"Enter the code or invitation link.") preferredStyle:UIAlertControllerStyleAlert];
    [a addTextFieldWithConfigurationHandler:^(UITextField *f){f.placeholder=@"HVMC";f.autocorrectionType=UITextAutocorrectionTypeNo;}];
    [a addAction:[UIAlertAction actionWithTitle:tr(@"Annuleren",@"Cancel") style:UIAlertActionStyleCancel handler:nil]];
    [a addAction:[UIAlertAction actionWithTitle:tr(@"Activeren",@"Activate") style:UIAlertActionStyleDefault handler:^(UIAlertAction *action){
        NSString *code=[a.textFields.firstObject.text stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet];
        if([code hasPrefix:@"https://"]){NSURLComponents *u=[NSURLComponents componentsWithString:code];code=([u.host isEqual:@"accounts.hvmc.nl"]&&[u.path isEqual:@"/activate.html"]&&(!u.port||u.port.integerValue==443)&&!u.user)?u.fragment:nil;}
        code=code.uppercaseString;
        if(!code||[code rangeOfString:@"^[A-Z0-9]{10}$" options:NSRegularExpressionSearch].location==NSNotFound){alert(vc,tr(@"Ongeldige code.",@"Invalid code."));return;}
        preparing=YES;
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED,0),^{
            NSInteger status=0;NSString *client=identity();
            NSDictionary *r=client?request(@"/v1/launcher/pc/register",nil,@{@"clientId":client,@"code":code,@"name":UIDevice.currentDevice.model},&status):nil;
            BOOL ok=status==200&&[r[@"deviceToken"] isKindOfClass:NSString.class]&&saveKey(@"token",r[@"deviceToken"]);
            dispatch_async(dispatch_get_main_queue(),^{preparing=NO;alert(vc,ok?tr(@"Licentie actief. Druk opnieuw op Spelen.",@"Licence active. Press Play again."):tr(@"Activatie mislukt.",@"Activation failed."));});
        });
    }]];
    [vc presentViewController:a animated:YES completion:nil];
}
BOOL HVMCActive(void){@synchronized(NSProcessInfo.processInfo){return leaseId!=nil&&leaseNow()<deadline;}}
static NSDictionary *leaseBody(void){return @{@"clientId":deviceId,@"leaseId":leaseId};}
// Detach exactly one active lease before returning the pool account. Never delete
// the Keychain device token on a normal game exit, download failure or timeout.
static void releaseLease(BOOL synchronous){
    NSString *oldId,*token,*client,*path;
    @synchronized(NSProcessInfo.processInfo){
        if(!leaseId)return;
        oldId=leaseId;token=deviceToken;client=deviceId;path=metadataPath;
        releasing=YES;leaseId=nil;deadline=0;
        if(pulse){dispatch_source_cancel(pulse);pulse=nil;}
        if(watchdog){dispatch_source_cancel(watchdog);watchdog=nil;}
        unsetenv("HVMC_MC_ACCESS_TOKEN");metadataPath=nil;deviceToken=nil;deviceId=nil;
    }
    if(path)[NSFileManager.defaultManager removeItemAtPath:path error:nil];
    BaseAuthenticator.current=nil;
    void (^finish)(void)=^{
        if(oldId&&client&&token){NSInteger status;request(@"/v1/launcher/lease/release",token,@{@"clientId":client,@"leaseId":oldId},&status);}
        @synchronized(NSProcessInfo.processInfo){releasing=NO;}
    };
    if(synchronous)finish();else dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY,0),finish);
}
void HVMCRelease(void){releaseLease(NO);}
void HVMCReleaseCompletedGame(void){releaseLease(YES);}
static void releaseAtExit(void){HVMCReleaseCompletedGame();}
static void renew(void){
    NSDictionary *body;NSString *token;
    @synchronized(NSProcessInfo.processInfo){if(!leaseId)return;body=leaseBody();token=deviceToken;}
    NSTimeInterval started=leaseNow();
    NSInteger status;NSDictionary *r=request(@"/v1/launcher/lease/heartbeat",token,body,&status);
    @synchronized(NSProcessInfo.processInfo){
        if(![leaseId isEqual:body[@"leaseId"]])return;
        if(status==401||status==403){
            // Lease expiry or a rejected heartbeat ends the game, not registration.
            if([r[@"licenseRevoked"] boolValue])SecItemDelete((__bridge CFDictionaryRef)query(@"token"));
            unsetenv("HVMC_MC_ACCESS_TOKEN");_exit(0);
        }
        NSTimeInterval next=started+leaseDuration(r);
        if(status==200&&[r[@"ok"] boolValue]&&leaseNow()<deadline&&leaseNow()<next)deadline=next;
    }
}
void HVMCPrepare(UIViewController *vc,void (^ready)(void)){
    if(HVMCActive()){ready();return;}if(preparing)return;
    @synchronized(NSProcessInfo.processInfo){
        if(releasing||leaseId){alert(vc,tr(@"Even wachten tot het Minecraft-account is vrijgegeven.",@"Wait for the Minecraft account to be released."));return;}
    }
    NSString *token=readKey(@"token");if(!token.length){HVMCActivate(vc);return;}
    preparing=YES;
    NSString *osVersion=UIDevice.currentDevice.systemVersion;
    NSString *version=NSBundle.mainBundle.infoDictionary[@"CFBundleShortVersionString"]?:@"0.0";
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED,0),^{
        NSString *client=identity();NSInteger status=0;
        NSDictionary *r=client?request(@"/v1/launcher/pc/heartbeat",token,@{@"clientId":client,@"osVersion":[@"iOS " stringByAppendingString:osVersion],@"launcherVersion":version},&status):nil;
        if([r[@"licenseRevoked"] boolValue]||([r[@"codeRequired"] boolValue]&&![r[@"blocked"] boolValue]))SecItemDelete((__bridge CFDictionaryRef)query(@"token"));
        r=status==200?request(@"/v1/launcher/lease/acquire",token,@{@"clientId":client},&status):nil;
        NSString *idValue=r[@"leaseId"],*name=r[@"username"],*uuid=r[@"uuid"],*access=r[@"minecraftAccessToken"];
        BOOL ok=status==200&&[idValue isKindOfClass:NSString.class]&&[name isKindOfClass:NSString.class]&&[uuid isKindOfClass:NSString.class]&&[access isKindOfClass:NSString.class]&&access.length&&[name rangeOfString:@"^[A-Za-z0-9_]{1,16}$" options:NSRegularExpressionSearch].location!=NSNotFound&&[uuid rangeOfString:@"^[0-9a-fA-F-]{32,36}$" options:NSRegularExpressionSearch].location!=NSNotFound;
        if(ok){
            NSTimeInterval started=leaseNow();
            NSDictionary *hb=request(@"/v1/launcher/lease/heartbeat",token,@{@"clientId":client,@"leaseId":idValue},&status);
            NSTimeInterval next=started+leaseDuration(hb);
            ok=status==200&&[hb[@"ok"] boolValue]&&leaseNow()<next;
            if(ok){
                NSString *home=@(getenv("AME_HOME"));
                NSString *path=[[home stringByAppendingPathComponent:@"accounts"] stringByAppendingPathComponent:[name stringByAppendingString:@".json"]];
                // Only public profile metadata is persisted. The token stays in this process only.
                NSDictionary *profile=@{@"username":name,@"profileId":uuid,@"xuid":idValue,@"expiresAt":@((long long)(NSDate.date.timeIntervalSince1970+3600)*1000),@"isMicrosoft":@YES,@"hvmcLeaseMetadata":@YES};
                NSData *json=[NSJSONSerialization dataWithJSONObject:profile options:0 error:nil];
                // Remove only a stale marker created by this integration; never overwrite a personal account.
                NSData *previous=[NSData dataWithContentsOfFile:path];
                id previousJSON=previous?[NSJSONSerialization JSONObjectWithData:previous options:0 error:nil]:nil;
                if([previousJSON isKindOfClass:NSDictionary.class]&&[previousJSON[@"hvmcLeaseMetadata"] boolValue])
                    [NSFileManager.defaultManager removeItemAtPath:path error:nil];
                ok=![NSFileManager.defaultManager fileExistsAtPath:path]&&[json writeToFile:path options:NSDataWritingAtomic error:nil];
                if(ok){
                    @synchronized(NSProcessInfo.processInfo){leaseId=idValue;deviceId=client;deviceToken=token;metadataPath=path;deadline=next;setenv("HVMC_MC_ACCESS_TOKEN",access.UTF8String,1);}
                    // Also cover the normal POSIX exit path if the JVM calls exit() instead of returning.
                    static dispatch_once_t exitHook;
                    dispatch_once(&exitHook, ^{ atexit(releaseAtExit); });
                    // Set current in-memory account without saving a personal credential.
                    dispatch_async(dispatch_get_main_queue(),^{BaseAuthenticator *auth=[BaseAuthenticator new];auth.authData=[profile mutableCopy];BaseAuthenticator.current=auth;});
                    pulse=dispatch_source_create(DISPATCH_SOURCE_TYPE_TIMER,0,0,dispatch_get_global_queue(QOS_CLASS_UTILITY,0));
                    dispatch_source_set_timer(pulse,dispatch_time(DISPATCH_TIME_NOW,4*NSEC_PER_SEC),4*NSEC_PER_SEC,0);dispatch_source_set_event_handler(pulse,^{renew();});dispatch_resume(pulse);
                    watchdog=dispatch_source_create(DISPATCH_SOURCE_TYPE_TIMER,0,0,dispatch_get_global_queue(QOS_CLASS_USER_INITIATED,0));
                    dispatch_source_set_timer(watchdog,dispatch_time(DISPATCH_TIME_NOW,NSEC_PER_SEC),NSEC_PER_SEC,0);dispatch_source_set_event_handler(watchdog,^{@synchronized(NSProcessInfo.processInfo){if(leaseId&&leaseNow()>=deadline){unsetenv("HVMC_MC_ACCESS_TOKEN");_exit(0);}}});dispatch_resume(watchdog);
                }
            }
        }
        if(!ok&&[idValue isKindOfClass:NSString.class]&&client){NSInteger ignored;request(@"/v1/launcher/lease/release",token,@{@"clientId":client,@"leaseId":idValue},&ignored);}
        dispatch_async(dispatch_get_main_queue(),^{preparing=NO;if(ok)ready();else alert(vc,tr(@"Geen actieve licentie of vrij Minecraft-account.",@"No active licence or free Minecraft account."));});
    });
}
static NSInteger versionNumber(NSString *s){
    if(![s isKindOfClass:NSString.class]||[s rangeOfString:@"^[0-9]{1,4}\\.[0-9]{1,3}$" options:NSRegularExpressionSearch].location==NSNotFound)return -1;
    NSArray *p=[s componentsSeparatedByString:@"."];return [p[0] integerValue]*1000+[p[1] integerValue];
}
// iOS can download and verify the selected sideload IPA, but only the OS or
// a supported signing/management tool can actually install it.
static NSString *const ipaAsset=@"HVMC-iOS-sideload.ipa";
static NSString *ipaURL(NSString *tag,NSString *name){
    return [NSString stringWithFormat:@"https://github.com/Bendemen-Studios/HVMC/releases/download/%@/%@",tag,name];
}
static NSString *fileHash(NSURL *url){
    NSInputStream *stream=[NSInputStream inputStreamWithURL:url];[stream open];
    CC_SHA256_CTX hash;CC_SHA256_Init(&hash);uint8_t bytes[65536],digest[CC_SHA256_DIGEST_LENGTH];NSInteger n;
    while((n=[stream read:bytes maxLength:sizeof(bytes)])>0)CC_SHA256_Update(&hash,bytes,(CC_LONG)n);
    [stream close];if(n<0)return nil;
    CC_SHA256_Final(digest,&hash);NSMutableString *hex=[NSMutableString string];
    for(int i=0;i<CC_SHA256_DIGEST_LENGTH;i++)[hex appendFormat:@"%02x",digest[i]];
    return hex;
}
@interface HVMCIPADownload : NSObject<NSURLSessionDownloadDelegate>
@property(nonatomic,strong) UIViewController *host;
@property(nonatomic,strong) UIViewController *sheet;
@property(nonatomic,strong) UILabel *label;
@property(nonatomic,strong) UIProgressView *bar;
@property(nonatomic,strong) UIActivityIndicatorView *spinner;
@property(nonatomic,copy) NSString *tag,*published,*expected;
@property(nonatomic,strong) NSURLSession *session;
@property(nonatomic,strong) NSURL *file;
@property(nonatomic) BOOL failed;
-(void)begin;
@end
@implementation HVMCIPADownload
-(void)finish:(NSURL *)file {
    NSURLSession *session=self.session;self.session=nil;[session finishTasksAndInvalidate];
    dispatch_async(dispatch_get_main_queue(),^{
        updating=NO;
        [self.sheet dismissViewControllerAnimated:YES completion:^{
            if(!file){alert(self.host,tr(@"Update niet beschikbaar of verificatie mislukt.",@"Update unavailable or verification failed."));return;}
            UIActivityViewController *share=[[UIActivityViewController alloc] initWithActivityItems:@[file] applicationActivities:nil];
            share.popoverPresentationController.sourceView=self.host.view;
            share.popoverPresentationController.sourceRect=CGRectMake(CGRectGetMidX(self.host.view.bounds),CGRectGetMidY(self.host.view.bounds),1,1);
            share.completionWithItemsHandler=^(UIActivityType type,BOOL completed,NSArray *items,NSError *error){[[NSFileManager defaultManager] removeItemAtURL:file.URLByDeletingLastPathComponent error:nil];};
            [self.host presentViewController:share animated:YES completion:nil];
        }];
    });
}
-(void)begin{
    self.sheet=[UIViewController new];self.sheet.modalPresentationStyle=UIModalPresentationFormSheet;self.sheet.modalInPresentation=YES;
    self.sheet.view.backgroundColor=UIColor.systemBackgroundColor;
    self.label=[UILabel new];self.label.numberOfLines=0;self.label.textAlignment=NSTextAlignmentCenter;
    self.label.text=tr(@"Update voorbereiden…",@"Preparing update…");
    self.bar=[[UIProgressView alloc] initWithProgressViewStyle:UIProgressViewStyleDefault];self.bar.hidden=YES;
    self.spinner=[[UIActivityIndicatorView alloc] initWithActivityIndicatorStyle:UIActivityIndicatorViewStyleMedium];[self.spinner startAnimating];
    UIStackView *stack=[[UIStackView alloc] initWithArrangedSubviews:@[self.label,self.bar,self.spinner]];
    stack.axis=UILayoutConstraintAxisVertical;stack.spacing=16;stack.translatesAutoresizingMaskIntoConstraints=NO;[self.sheet.view addSubview:stack];
    [NSLayoutConstraint activateConstraints:@[[stack.leadingAnchor constraintEqualToAnchor:self.sheet.view.safeAreaLayoutGuide.leadingAnchor constant:24],[stack.trailingAnchor constraintEqualToAnchor:self.sheet.view.safeAreaLayoutGuide.trailingAnchor constant:-24],[stack.centerYAnchor constraintEqualToAnchor:self.sheet.view.centerYAnchor]]];
    [self.host presentViewController:self.sheet animated:YES completion:nil];
    NSURLSessionConfiguration *config=NSURLSessionConfiguration.ephemeralSessionConfiguration;config.timeoutIntervalForResource=900;
    self.session=[NSURLSession sessionWithConfiguration:config delegate:self delegateQueue:nil];
    [[self.session dataTaskWithURL:[NSURL URLWithString:ipaURL(self.tag,[ipaAsset stringByAppendingString:@".sha256"])] completionHandler:^(NSData *data,NSURLResponse *response,NSError *error){
        NSString *line=data.length<=4096?[[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding]:nil;
        NSString *pattern=@"^[0-9a-fA-F]{64}\\s+\\*?HVMC-iOS-sideload\\.ipa\\s*$";
        if(error||[(NSHTTPURLResponse *)response statusCode]!=200||![response.URL.scheme isEqual:@"https"]||!line||[line rangeOfString:pattern options:NSRegularExpressionSearch].location==NSNotFound){[self finish:nil];return;}
        self.expected=[[line substringToIndex:64] lowercaseString];
        [[self.session downloadTaskWithURL:[NSURL URLWithString:ipaURL(self.tag,ipaAsset)]] resume];
    }] resume];
}
-(void)URLSession:(NSURLSession *)session downloadTask:(NSURLSessionDownloadTask *)task didWriteData:(int64_t)bytesWritten totalBytesWritten:(int64_t)bytes totalBytesExpectedToWrite:(int64_t)total{
    if(bytes>1500000000LL){[task cancel];return;}
    dispatch_async(dispatch_get_main_queue(),^{
        BOOL known=total>0;self.bar.hidden=!known;self.spinner.hidden=known;
        if(known)[self.bar setProgress:MIN(1.0,(double)bytes/total) animated:YES];
        NSString *size=known?[NSString stringWithFormat:@"%.1f / %.1f MB (%.0f%%)",bytes/1048576.0,total/1048576.0,MIN(100.0,bytes*100.0/total)]:[NSString stringWithFormat:@"%.1f MB",bytes/1048576.0];
        self.label.text=[NSString stringWithFormat:@"%@ %@\n%@",tr(@"Downloaden",@"Downloading"),self.tag,size];
    });
}
-(void)URLSession:(NSURLSession *)session downloadTask:(NSURLSessionDownloadTask *)task didFinishDownloadingToURL:(NSURL *)location{
    if([(NSHTTPURLResponse *)task.response statusCode]!=200||![task.response.URL.scheme isEqual:@"https"]){self.failed=YES;return;}
    dispatch_async(dispatch_get_main_queue(),^{self.bar.hidden=YES;self.spinner.hidden=NO;self.label.text=tr(@"Update controleren…",@"Verifying update…");});
    NSURL *dir=[NSURL fileURLWithPath:[NSTemporaryDirectory() stringByAppendingPathComponent:NSUUID.UUID.UUIDString] isDirectory:YES];
    NSFileManager *fm=NSFileManager.defaultManager;
    if(![fm createDirectoryAtURL:dir withIntermediateDirectories:YES attributes:nil error:nil]){self.failed=YES;return;}
    NSURL *file=[dir URLByAppendingPathComponent:ipaAsset];
    if(![fm moveItemAtURL:location toURL:file error:nil]||![fileHash(file) isEqual:self.expected]){
        [fm removeItemAtURL:dir error:nil];self.failed=YES;return;
    }
    NSInteger status;NSDictionary *fresh=request(@"/v1/launcher/releases/launcher/current",nil,nil,&status);
    if(status!=200||![fresh[@"sourceRef"] isEqual:self.tag]||![(fresh[@"publishedAt"]?:@"") isEqual:self.published]){
        [fm removeItemAtURL:dir error:nil];self.failed=YES;return;
    }
    self.file=file;
}
-(void)URLSession:(NSURLSession *)session task:(NSURLSessionTask *)task didCompleteWithError:(NSError *)error{
    if(![task isKindOfClass:NSURLSessionDownloadTask.class])return;
    [self finish:(!error&&!self.failed)?self.file:nil];
}
@end
void HVMCCheckUpdate(UIViewController *vc){
    if(updating)return;updating=YES;
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY,0),^{
        NSInteger status;NSDictionary *r=request(@"/v1/launcher/releases/launcher/current",nil,nil,&status);
        NSString *v=r[@"version"],*local=NSBundle.mainBundle.infoDictionary[@"CFBundleShortVersionString"];
        BOOL available=status==200&&versionNumber(local)>=0&&versionNumber(v)>versionNumber(local)&&[r[@"sourceRef"] isEqual:[@"v" stringByAppendingString:v]];
        dispatch_async(dispatch_get_main_queue(),^{
            if(!available||vc.presentedViewController||!vc.view.window){updating=NO;return;}
            UIAlertController *a=[UIAlertController alertControllerWithTitle:[@"HVMC " stringByAppendingString:v] message:tr(@"Goedgekeurde iOS-update downloaden? Installatie vereist een geschikte ondertekening of schoolbeheer.",@"Download the approved iOS update? Installation requires compatible signing or school management.") preferredStyle:UIAlertControllerStyleAlert];
            [a addAction:[UIAlertAction actionWithTitle:tr(@"Annuleren",@"Cancel") style:UIAlertActionStyleCancel handler:^(UIAlertAction *action){updating=NO;}]];
            [a addAction:[UIAlertAction actionWithTitle:tr(@"Downloaden",@"Download") style:UIAlertActionStyleDefault handler:^(UIAlertAction *action){
                HVMCIPADownload *download=[HVMCIPADownload new];download.host=vc;download.tag=r[@"sourceRef"];download.published=r[@"publishedAt"]?:@"";
                dispatch_after(dispatch_time(DISPATCH_TIME_NOW,300*NSEC_PER_MSEC),dispatch_get_main_queue(),^{[download begin];});
            }]];
            [vc presentViewController:a animated:YES completion:nil];
        });
    });
}
