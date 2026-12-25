#import <UIKit/UIKit.h>

// Read by the Godot UI on the main thread. A preview must not synthesize
// mouse motion: doing so can pan the map or change a pending destination.
static BOOL hovering;
static CGPoint pencilPosition;
static int pendingAction;
static CGPoint actionPosition;

// Sample only when an unplugged foreground session starts and when
// Preferences opens. Background time and charging invalidate the baseline.
static int initialLevel = -1;
static NSTimeInterval started;
static int batteryPercent(void) {
    float level = UIDevice.currentDevice.batteryLevel;
    return level < 0 ? -1 : (int)(level * 100 + 0.5f);
}

__attribute__((visibility("default"), used))
int OpenCiv3Battery(int *initial, int *minutes) {
    int current = batteryPercent();
    BOOL unplugged = UIDevice.currentDevice.batteryState == UIDeviceBatteryStateUnplugged;
    if (!unplugged || current < 0) initialLevel = -1;
    else if (initialLevel < 0 || current > initialLevel) {
        initialLevel = current;
        started = NSProcessInfo.processInfo.systemUptime;
    }
    *initial = initialLevel;
    *minutes = initialLevel < 0 ? 0 : (int)((NSProcessInfo.processInfo.systemUptime - started) / 60);
    return current;
}

// For display only. Store builds may not include a development profile.
__attribute__((visibility("default"), used))
int64_t OpenCiv3ProfileExpiry(void) {
    NSURL *url = [NSBundle.mainBundle URLForResource:@"embedded" withExtension:@"mobileprovision"];
    if (!url) return 0;
    NSData *data = [NSData dataWithContentsOfURL:url];
    if (!data) return 0;
    NSRange begin = [data rangeOfData:[@"<?xml" dataUsingEncoding:NSUTF8StringEncoding]
                              options:0 range:NSMakeRange(0, data.length)];
    if (begin.location == NSNotFound) return 0;
    NSRange end = [data rangeOfData:[@"</plist>" dataUsingEncoding:NSUTF8StringEncoding]
                            options:0 range:NSMakeRange(begin.location, data.length - begin.location)];
    if (end.location == NSNotFound) return 0;
    NSData *plist = [data subdataWithRange:NSMakeRange(begin.location, NSMaxRange(end) - begin.location)];
    id values = [NSPropertyListSerialization propertyListWithData:plist options:0 format:NULL error:NULL];
    if (![values isKindOfClass:NSDictionary.class]) return 0;
    NSDate *date = values[@"ExpirationDate"];
    return [date isKindOfClass:NSDate.class] ? (int64_t)date.timeIntervalSince1970 : 0;
}

__attribute__((visibility("default"), used))
int OpenCiv3PencilHover(float *x, float *y) {
    if (!hovering) return 0;
    *x = (float)pencilPosition.x;
    *y = (float)pencilPosition.y;
    return 1;
}

// Consume once. A squeeze can arrive after the tip leaves hover range.
__attribute__((visibility("default"), used))
int OpenCiv3PencilAction(float *x, float *y) {
    int action = pendingAction;
    pendingAction = 0;
    *x = (float)actionPosition.x;
    *y = (float)actionPosition.y;
    return action;
}

// Godot 4.4 owns a single window and initializes the renderer in its app
// delegate. Attach that same window to UIKit's scene, including on reconnect.
@interface OpenCiv3SceneDelegate : UIResponder <UIWindowSceneDelegate, UIPencilInteractionDelegate>
@property(nonatomic, strong) UIWindow *window;
@property(nonatomic, strong) UIHoverGestureRecognizer *pencil;
@property(nonatomic, strong) UIPencilInteraction *pencilActions;
@end

@implementation OpenCiv3SceneDelegate

- (void)scene:(UIScene *)scene willConnectToSession:(UISceneSession *)session
        options:(UISceneConnectionOptions *)connectionOptions {
    if (![scene isKindOfClass:UIWindowScene.class]) {
        return;
    }
    self.window = UIApplication.sharedApplication.delegate.window;
    self.window.windowScene = (UIWindowScene *)scene;
    [self.window makeKeyAndVisible];

    hovering = NO;
    pendingAction = 0;
    [self.pencilActions.view removeInteraction:self.pencilActions];
    self.pencilActions = [[UIPencilInteraction alloc] init];
    self.pencilActions.delegate = self;
    [self.window addInteraction:self.pencilActions];
    [self.pencil.view removeGestureRecognizer:self.pencil];
    self.pencil = [[UIHoverGestureRecognizer alloc] initWithTarget:self action:@selector(pencilMoved:)];
    self.pencil.allowedTouchTypes = @[@(UITouchTypePencil)];
    self.pencil.cancelsTouchesInView = NO;
    [self.window addGestureRecognizer:self.pencil];
}

- (void)pencilInteractionDidTap:(UIPencilInteraction *)interaction {
    if (UIPencilInteraction.preferredTapAction != UIPencilPreferredActionIgnore) pendingAction = 1;
}

- (void)pencilInteraction:(UIPencilInteraction *)interaction didReceiveTap:(UIPencilInteractionTap *)tap
        API_AVAILABLE(ios(17.5)) {
    [self pencilInteractionDidTap:interaction];
}

- (void)pencilInteraction:(UIPencilInteraction *)interaction didReceiveSqueeze:(UIPencilInteractionSqueeze *)squeeze
        API_AVAILABLE(ios(17.5)) {
    if (squeeze.phase != UIPencilInteractionPhaseEnded ||
        UIPencilInteraction.preferredSqueezeAction == UIPencilPreferredActionIgnore) return;
    if (squeeze.hoverPose) {
        CGRect bounds = self.window.bounds;
        CGPoint point = squeeze.hoverPose.location;
        if (!CGRectContainsPoint(bounds, point)) return;
        actionPosition = CGPointMake((point.x - CGRectGetMinX(bounds)) / CGRectGetWidth(bounds),
                                     (point.y - CGRectGetMinY(bounds)) / CGRectGetHeight(bounds));
    } else if (hovering) {
        actionPosition = pencilPosition;
    } else {
        pendingAction = 3; // No tip location. Inspect the selected unit.
        return;
    }
    pendingAction = 2;
}

- (void)pencilMoved:(UIHoverGestureRecognizer *)gesture {
    hovering = NO;
    if (gesture.state != UIGestureRecognizerStateBegan && gesture.state != UIGestureRecognizerStateChanged) return;
    CGRect bounds = self.window.bounds;
    CGPoint point = [gesture locationInView:self.window];
    if (!CGRectContainsPoint(bounds, point)) return;
    pencilPosition = CGPointMake((point.x - CGRectGetMinX(bounds)) / CGRectGetWidth(bounds),
                                 (point.y - CGRectGetMinY(bounds)) / CGRectGetHeight(bounds));
    hovering = YES;
}

- (void)sceneDidDisconnect:(UIScene *)scene {
    [self stopBatterySample];
    hovering = NO;
    pendingAction = 0;
    [self.pencilActions.view removeInteraction:self.pencilActions];
    self.pencilActions = nil;
    [self.window removeGestureRecognizer:self.pencil];
    self.pencil = nil;
}

// UIKit routes these notifications to the scene instead of the app delegate.
// Forward them to the engine so rendering and input resume after suspension.
- (void)resetBatterySample:(NSNotification *)note {
    initialLevel = -1;
    int level, minutes;
    OpenCiv3Battery(&level, &minutes);
}

- (void)stopBatterySample {
    [NSNotificationCenter.defaultCenter removeObserver:self name:UIDeviceBatteryStateDidChangeNotification object:nil];
    UIDevice.currentDevice.batteryMonitoringEnabled = NO;
    initialLevel = -1;
}

- (void)sceneDidBecomeActive:(UIScene *)scene {
    UIDevice.currentDevice.batteryMonitoringEnabled = YES;
    [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(resetBatterySample:)
                                              name:UIDeviceBatteryStateDidChangeNotification object:nil];
    [self resetBatterySample:nil];
    UIApplication *app = UIApplication.sharedApplication;
    [app.delegate applicationDidBecomeActive:app];
}

- (void)sceneWillResignActive:(UIScene *)scene {
    [self stopBatterySample];
    hovering = NO;
    pendingAction = 0;
    UIApplication *app = UIApplication.sharedApplication;
    [app.delegate applicationWillResignActive:app];
}

- (void)sceneDidEnterBackground:(UIScene *)scene {
    UIApplication *app = UIApplication.sharedApplication;
    [app.delegate applicationDidEnterBackground:app];
}

- (void)sceneWillEnterForeground:(UIScene *)scene {
    UIApplication *app = UIApplication.sharedApplication;
    [app.delegate applicationWillEnterForeground:app];
}

@end
