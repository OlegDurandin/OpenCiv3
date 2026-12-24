#import <UIKit/UIKit.h>

// Godot 4.4 owns a single window and initializes the renderer in its app
// delegate. Attach that same window to UIKit's scene, including on reconnect.
@interface OpenCiv3SceneDelegate : UIResponder <UIWindowSceneDelegate>
@property(nonatomic, strong) UIWindow *window;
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
}

// UIKit routes these notifications to the scene instead of the app delegate.
// Forward them to the engine so rendering and input resume after suspension.
- (void)sceneDidBecomeActive:(UIScene *)scene {
    UIApplication *app = UIApplication.sharedApplication;
    [app.delegate applicationDidBecomeActive:app];
}

- (void)sceneWillResignActive:(UIScene *)scene {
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
