using System;
using C7Engine;
using C7GameData;

// An AI city can post a notice for its owner. Waiting one display frame for
// each invisible notice delays the start of the next human turn.
internal static class TouchTurnInbox {
	internal static void Process(ID controller, Action<MessageToUI> deliver) {
		// Bound work even when a scenario posts hundreds of updates. A visible
		// notice, prompt, or turn boundary always gets its own frame.
		for (int i = 0; i < 64 && EngineStorage.TryDequeueNextMessageToUI(out var message); i++) {
			if (message is MsgShowTemporaryPopup notice && notice.controllerId != controller) continue;
			deliver(message);
			break;
		}
	}
}
