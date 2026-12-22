using System;
using System.IO;
using Blast;
using System.Text.RegularExpressions;
using System.Text;

namespace QueryCiv3 {
	public struct ByteBitmap {
		private byte Flags;
		public bool this[int i] { get => ((Flags >> i) & 1) == 1; }
	}

	public struct IntBitmap {
		private int Flags;
		public bool this[int i] { get => ((Flags >> i) & 1) == 1; }
	}

	public class Util {
		public static readonly Encoding Windows1252;
		public static readonly Encoding Windows1251;

		// The code page the BIQ and SAV text is read in: that of the Civ3
		// edition, 1252 for the English and Western European ones, 1251 for
		// the Russian one. The files don't say which; the importer sets it
		// from the edition's text files (see DetectEncoding).
		public static Encoding Civ3Encoding;

		static Util() {
			Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
			Windows1252 = Encoding.GetEncoding(1252);
			Windows1251 = Encoding.GetEncoding(1251);
			Civ3Encoding = Windows1252;
		}

		// The code page of a Civ3 text file. Russian text is mostly letters
		// in the 0xC0-0xFF range, where the Western code page has only the odd
		// accented letter.
		public static Encoding DetectEncoding(byte[] bytes) {
			int upper = 0;
			int latin = 0;
			foreach (byte b in bytes) {
				if (b >= 0xC0) {
					++upper;
				} else if ((b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z')) {
					++latin;
				}
			}
			return upper > latin ? Windows1251 : Windows1252;
		}

		public static byte[] ReadFile(string pathName) {
			byte[] MyFileData = File.ReadAllBytes(pathName);
			if (MyFileData[0] == 0x00 && (MyFileData[1] == 0x04 || MyFileData[1] == 0x05 || MyFileData[1] == 0x06)) {
				return Decompress(MyFileData);
			}
			return MyFileData;
		}

		public static byte[] Decompress(byte[] compressedBytes) {
			MemoryStream DecompressedStream = new MemoryStream();
			BlastDecoder Decompressor = new BlastDecoder(new MemoryStream(compressedBytes, writable: false), DecompressedStream);
			Decompressor.Decompress();
			return DecompressedStream.ToArray();
		}

		public static string GetString(byte[] bytes) {
			string Out = Civ3Encoding.GetString(bytes);
			Regex TrimAfterNull = new Regex(@"^[^\0]*");
			Match NoNullMatch = TrimAfterNull.Match(Out);
			return NoNullMatch.Value;
		}

		public static unsafe string GetString<T>(ref T structData, int start, int length) where T : unmanaged {
			byte[] Arr = new byte[length];
			fixed (void* dataPtr = &structData, arrPtr = Arr) {
				Buffer.MemoryCopy(((byte*)dataPtr) + start, (byte*)arrPtr, length, length);
			}
			return GetString(Arr);
		}

		public static bool GetFlag(byte flags, int index) {
			return ((flags >> index) & 1) == 1;
		}
	}
}
