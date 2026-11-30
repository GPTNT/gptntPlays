using System.Reflection;
using System.Runtime.Loader;

internal static class FeedbackVisibilityTests
{
	private const int Width = 512;
	private const int Height = 384;
	private static MethodInfo measure = null!;
	private static Type regionType = null!;

	private static int Main(string[] args)
	{
		if (args.Length != 3)
		{
			Console.Error.WriteLine("Usage: FeedbackVisibilityTests MOD_DLL GAME_MANAGED MOD_DEPENDENCIES");
			return 2;
		}
		AssemblyLoadContext.Default.Resolving += (_, name) =>
		{
			foreach (string directory in args.Skip(1))
			{
				string candidate = Path.Combine(directory, name.Name + ".dll");
				if (File.Exists(candidate)) return AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate);
			}
			return null;
		};
		Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
		regionType = assembly.GetType("FeedbackRegion", true)!;
		measure = assembly.GetType("GptntFeedback", true)!.GetMethod("Measure", BindingFlags.NonPublic | BindingFlags.Static)!;
		var tests = new (string Name, Action Run)[]
		{
			("v2 partial status uses the whole footprint", PartialStatus),
			("v2 center does not move with the visible subset", StableCenter),
			("v2 zero-visible status remains unavailable", ZeroVisible),
			("v2 oversized fully visible status is rejected", OversizedVisible),
			("v2 oversized partial status is rejected", OversizedPartial),
			("v2 circle covers complete boundary pixel cells", BoundaryPixelCells),
			("v1 partial status remains unavailable", LegacyPartial),
			("v1 fully visible oversized status preserves geometry", LegacyVisible),
			("v2 partial stage remains unavailable", PartialRectangle),
		};
		int failures = 0;
		foreach (var test in tests)
		{
			try { test.Run(); Console.WriteLine("PASS " + test.Name); }
			catch (Exception error) { failures++; Console.WriteLine("FAIL " + test.Name + ": " + error.Message); }
		}
		Console.WriteLine($"{tests.Length - failures} passed; {failures} failed");
		return failures == 0 ? 0 : 1;
	}

	private static byte[] Pixels(params (int X, int Y)[] points)
	{
		byte[] bytes = new byte[Width * Height * 3];
		foreach (var point in points) bytes[((Height - point.Y - 1) * Width + point.X) * 3] = 1;
		return bytes;
	}

	private static object Measure(byte[] footprint, byte[] visible, int version = 2, string kind = "status")
	{
		object region = Activator.CreateInstance(regionType)!;
		regionType.GetField("id")!.SetValue(region, "bomb/module/7/" + kind);
		regionType.GetField("kind")!.SetValue(region, kind);
		regionType.GetField("shape")!.SetValue(region, kind == "status" ? "circle" : "rectangle");
		object[] arguments = [region, 1, footprint, visible, Width, Height, false];
		// The previous capture applied its v2 radius after the shared measurement.
		bool legacyMeasurement = measure.GetParameters().Length == arguments.Length;
		if (!legacyMeasurement) arguments = [.. arguments, version];
		measure.Invoke(null, arguments);
		if (legacyMeasurement && version == 2 && Field<string>(region, "visibility") == "visible")
			regionType.GetField("radius")!.SetValue(region, 24f);
		return region;
	}

	private static T Field<T>(object region, string name) => (T) regionType.GetField(name)!.GetValue(region)!;
	private static void Equal<T>(T actual, T expected)
	{
		if (!EqualityComparer<T>.Default.Equals(actual, expected)) throw new Exception($"Expected {expected}, got {actual}");
	}
	private static void Center(object region, float x, float y)
	{
		float[] center = Field<float[]>(region, "center");
		Equal(center[0], x); Equal(center[1], y);
	}
	private static readonly (int X, int Y)[] Small = [(200, 100), (203, 100), (200, 103), (203, 103)];
	private static readonly (int X, int Y)[] Large = [(100, 100), (160, 100)];

	private static void PartialStatus()
	{
		object region = Measure(Pixels(Small), Pixels(Small[0]));
		Equal(Field<string>(region, "visibility"), "visible");
		Center(region, 202, 102); Equal(Field<float>(region, "radius"), 24);
	}
	private static void StableCenter()
	{
		object left = Measure(Pixels(Small), Pixels(Small[0]));
		object right = Measure(Pixels(Small), Pixels(Small[^1]));
		Equal(Field<string>(left, "visibility"), "visible"); Equal(Field<string>(right, "visibility"), "visible");
		Center(left, 202, 102); Center(right, 202, 102);
	}
	private static void ZeroVisible() => Equal(Field<string>(Measure(Pixels(Small), Pixels()), "visibility"), "unavailable");
	private static void OversizedVisible() => Equal(Field<string>(Measure(Pixels(Large), Pixels(Large)), "visibility"), "unavailable");
	private static void OversizedPartial() => Equal(Field<string>(Measure(Pixels(Large), Pixels(Large[0])), "visibility"), "unavailable");
	private static void BoundaryPixelCells()
	{
		byte[] fitting = Pixels((100, 100), (146, 100));
		Equal(Field<string>(Measure(fitting, fitting), "visibility"), "visible");
		byte[] outside = Pixels((100, 100), (147, 100));
		Equal(Field<string>(Measure(outside, outside), "visibility"), "unavailable");
	}
	private static void LegacyPartial() => Equal(Field<string>(Measure(Pixels(Small), Pixels(Small[0]), 1), "visibility"), "unavailable");
	private static void LegacyVisible()
	{
		object region = Measure(Pixels(Large), Pixels(Large), 1);
		Equal(Field<string>(region, "visibility"), "visible"); Center(region, 130.5f, 100.5f);
		Equal(Field<float>(region, "radius"), 28);
		Equal(string.Join(",", Field<int[]>(region, "bounds")), "96,96,165,105");
	}
	private static void PartialRectangle() => Equal(Field<string>(Measure(Pixels(Small), Pixels(Small[0]), 2, "stage"), "visibility"), "unavailable");
}
