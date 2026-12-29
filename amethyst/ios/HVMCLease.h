#import <UIKit/UIKit.h>
void HVMCActivate(UIViewController *controller);
void HVMCPrepare(UIViewController *controller, void (^ready)(void));
BOOL HVMCActive(void);
void HVMCRelease(void);
void HVMCReleaseCompletedGame(void);
void HVMCCheckUpdate(UIViewController *controller);
