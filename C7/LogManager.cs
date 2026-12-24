using System;
using Godot;
using Serilog;

public partial class LogManager : Node {
	public override void _Ready() {
		// The iPad uses NativeAOT. Avoid compiling a filter expression for
		// the four levels already covered by MinimumLevel.Information.
		Log.Logger = new LoggerConfiguration()
			.WriteTo.File(GamePaths.LogFilePath, buffered: true, flushToDiskInterval: TimeSpan.FromMilliseconds(2500), fileSizeLimitBytes: 52428800, //50 MB
						  outputTemplate: "[{Level:u3}] {Timestamp:HH:mm:ss} {SourceContext}: {Message:lj} {NewLine}{Exception}")
			.MinimumLevel.Information()
			.CreateLogger();

		Log.ForContext<LogManager>().Debug("Hello!");
	}

	public override void _Notification(int what) {
		if (what == ((long)DisplayServer.WindowEvent.CloseRequest)) {
			Log.ForContext<LogManager>().Debug("Goodbye!");
			Log.CloseAndFlush();
			GetTree().Quit();
		}
	}

	public static ILogger ForContext<T>() {
		return Log.ForContext<T>();
	}
}
