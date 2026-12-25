using System;
using System.Collections.Generic;
using ConvertCiv3Media;

// Keep recently decoded source pixels for changes of direction. Uploaded
// frames are independent, so evicting a file cannot interrupt playback.
internal sealed class TouchFlicCache(long budget) {
	private sealed record Entry(string Path, Flic Source, long Bytes);
	private readonly LinkedList<Entry> recent = new();
	private readonly Dictionary<string, LinkedListNode<Entry>> lookup = new();
	internal long Bytes { get; private set; }

	internal Flic Load(string path, Func<string, Flic> decode) {
		if (lookup.TryGetValue(path, out var node)) {
			recent.Remove(node);
			recent.AddFirst(node);
			return node.Value.Source;
		}

		var source = decode(path);
		long bytes = (long)source.Width * source.Height * source.Images.Length + source.Palette.Length;
		if (bytes > budget) return source;
		while (Bytes + bytes > budget) {
			var oldest = recent.Last.Value;
			lookup.Remove(oldest.Path);
			recent.RemoveLast();
			Bytes -= oldest.Bytes;
		}
		lookup.Add(path, recent.AddFirst(new Entry(path, source, bytes)));
		Bytes += bytes;
		return source;
	}

	internal void Clear() {
		recent.Clear();
		lookup.Clear();
		Bytes = 0;
	}
}
