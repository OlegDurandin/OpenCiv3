#import <UIKit/UIKit.h>

// Read by the Godot UI on the main thread. A preview must not synthesize
// mouse motion: doing so can pan the map or change a pending destination.
static BOOL hovering;
static CGPoint pencilPosition;

__attribute__((visibility("default"), used))
int OpenCiv3PencilHover(float *x, float *y) {
    if (!hovering) return 0;
    *x = (float)pencilPosition.x;
    *y = (float)pencilPosition.y;
    return 1;
}

// Godot 4.4 owns a single window and initializes the renderer in its app
// delegate. Attach that same window to UIKit's scene, including on reconnect.
@interface OpenCiv3SceneDelegate : UIResponder <UIWindowSceneDelegate>
@property(nonatomic, strong) UIWindow *window;
@property(nonatomic, strong) UIHoverGestureRecognizer *pencil;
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
    [self.pencil.view removeGestureRecognizer:self.pencil];
    self.pencil = [[UIHoverGestureRecognizer alloc] initWithTarget:self action:@selector(pencilMoved:)];
    self.pencil.allowedTouchTypes = @[@(UITouchTypePencil)];
    self.pencil.cancelsTouchesInView = NO;
    [self.window addGestureRecognizer:self.pencil];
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
    hovering = NO;
    [self.window removeGestureRecognizer:self.pencil];
    self.pencil = nil;
}

// UIKit routes these notifications to the scene instead of the app delegate.
// Forward them to the engine so rendering and input resume after suspension.
- (void)sceneDidBecomeActive:(UIScene *)scene {
    UIApplication *app = UIApplication.sharedApplication;
    [app.delegate applicationDidBecomeActive:app];
}

- (void)sceneWillResignActive:(UIScene *)scene {
    hovering = NO;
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
