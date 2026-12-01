using System.Reflection;
using System.Runtime.Loader;

internal static class FeedbackVisibilityTests
{
	private const int Width = 512;
	private const int Height = 384;
	private static MethodInfo measure = null!;
	private static MethodInfo overlaps = null!;
	private static MethodInfo proofRenderers = null!;
	private static Type regionType = null!;
	private static Type screenBoundsType = null!;
	private static Type groupType = null!;
	private static Type vector3Type = null!;
	private static Type boundsType = null!;
	private static MethodInfo finiteBounds = null!;
	private static MethodInfo scaleViewportPoint = null!;
	private static MethodInfo expandProjectedBounds = null!;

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
		Console.WriteLine("Loaded mod assembly: " + assembly.FullName);
		regionType = assembly.GetType("FeedbackRegion", true)!;
		Type feedbackType = assembly.GetType("GptntFeedback", true)!;
		measure = feedbackType.GetMethod("Measure", BindingFlags.NonPublic | BindingFlags.Static)!;
		screenBoundsType = feedbackType.GetNestedType("ScreenBounds", BindingFlags.NonPublic)!;
		overlaps = feedbackType.GetMethod("Overlaps", BindingFlags.NonPublic | BindingFlags.Static)!;
		groupType = feedbackType.GetNestedType("Group", BindingFlags.NonPublic)!;
		proofRenderers = feedbackType.GetMethod("ProofRenderers", BindingFlags.NonPublic | BindingFlags.Static)!;
		vector3Type = Type.GetType("UnityEngine.Vector3, UnityEngine.CoreModule", true)!;
		boundsType = Type.GetType("UnityEngine.Bounds, UnityEngine.CoreModule", true)!;
		finiteBounds = feedbackType.GetMethod("IsFiniteBounds", BindingFlags.NonPublic | BindingFlags.Static)!;
		scaleViewportPoint = feedbackType.GetMethod("TryScaleViewportPoint", BindingFlags.NonPublic | BindingFlags.Static)!;
		expandProjectedBounds = feedbackType.GetMethod("TryExpandProjectedBounds", BindingFlags.NonPublic | BindingFlags.Static)!;
		var tests = new (string Name, Action Run)[]
		{
			("v2 partial status uses the whole footprint", PartialStatus),
			("v2 center does not move with the visible subset", StableCenter),
			("v2 partial rectangle indicators use the whole footprint", PartialRectangles),
			("v2 zero-visible status remains unavailable", ZeroVisible),
			("v2 zero-visible rectangle remains unavailable", ZeroVisibleRectangle),
			("v2 unavailable regions expose footprint dimensions", UnavailableFootprint),
			("empty and visible regions omit footprint dimensions", FootprintOnlyWhenUncertain),
			("v1 unavailable regions omit footprint dimensions", LegacyFootprint),
			("zero-visible strikes prove physical sources while allowing glow", StrikePhysicalProof),
			("other indicators retain full-envelope proof", OtherIndicatorsFullEnvelopeProof),
			("projected disjoint regions can share captures", DisjointProjectedBounds),
			("projected overlapping regions require independent captures", OverlappingProjectedBounds),
			("non-finite world bounds are rejected", NonFiniteWorldBounds),
			("viewport scaling overflow is rejected", ViewportScalingOverflow),
			("projected slack overflow is rejected", ProjectedSlackOverflow),
			("v2 oversized fully visible status is rejected", OversizedVisible),
			("v2 oversized partial status is rejected", OversizedPartial),
			("v2 circle covers complete boundary pixel cells", BoundaryPixelCells),
			("v1 partial status remains unavailable", LegacyPartial),
			("v1 fully visible oversized status preserves geometry", LegacyVisible),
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
	private static void PartialRectangles()
	{
		foreach (string kind in new[] { "strikes", "keypad", "stage" })
		{
			object region = Measure(Pixels(Small), Pixels(Small[0]), kind: kind);
			Equal(Field<string>(region, "visibility"), "visible");
			Center(region, 202, 102);
			Equal(string.Join(",", Field<int[]>(region, "bounds")), "196,96,208,108");
		}
	}
	private static void ZeroVisible() => Equal(Field<string>(Measure(Pixels(Small), Pixels()), "visibility"), "unavailable");
	private static void ZeroVisibleRectangle() => Equal(Field<string>(Measure(Pixels(Small), Pixels(), kind: "strikes"), "visibility"), "unavailable");
	private static void UnavailableFootprint()
	{
		object region = Measure(Pixels((10, 20), (12, 21), (10, 21)), Pixels(), kind: "strikes");
		Equal(Field<int?>(region, "footprintPixels"), 3);
		Equal(Field<int?>(region, "footprintWidth"), 3);
		Equal(Field<int?>(region, "footprintHeight"), 2);
	}
	private static void FootprintOnlyWhenUncertain()
	{
		Equal(Field<int?>(Measure(Pixels(), Pixels()), "footprintPixels"), null);
		Equal(Field<int?>(Measure(Pixels(Small), Pixels(Small)), "footprintPixels"), null);
	}
	private static void LegacyFootprint() => Equal(Field<int?>(Measure(Pixels(Small), Pixels(), 1), "footprintPixels"), null);
	private static object ProofGroup(string kind, int sourceCount, int envelopeCount)
	{
		object group = Activator.CreateInstance(groupType, true)!;
		object region = Activator.CreateInstance(regionType)!;
		regionType.GetField("kind")!.SetValue(region, kind);
		groupType.GetField("Region")!.SetValue(group, region);
		var sources = (System.Collections.IList) groupType.GetField("Sources")!.GetValue(group)!;
		var envelope = (System.Collections.IList) groupType.GetField("Envelope")!.GetValue(group)!;
		for (int i = 0; i < sourceCount; i++) sources.Add(null);
		for (int i = 0; i < envelopeCount; i++) envelope.Add(null);
		return group;
	}
	private static void StrikePhysicalProof()
	{
		object group = ProofGroup("strikes", 2, 3);
		object selected = proofRenderers.Invoke(null, [group])!;
		Equal(((System.Collections.ICollection) selected).Count, 2);
	}
	private static void OtherIndicatorsFullEnvelopeProof()
	{
		object group = ProofGroup("status", 2, 3);
		object selected = proofRenderers.Invoke(null, [group])!;
		Equal(((System.Collections.ICollection) selected).Count, 3);
	}
	private static object ProjectedBounds(float minX, float minY, float maxX, float maxY)
	{
		object bounds = Activator.CreateInstance(screenBoundsType)!;
		foreach (var field in new[] { ("MinX", minX), ("MinY", minY), ("MaxX", maxX), ("MaxY", maxY) })
			screenBoundsType.GetField(field.Item1)!.SetValue(bounds, field.Item2);
		return bounds;
	}
	private static void DisjointProjectedBounds() => Equal((bool) overlaps.Invoke(null, [ProjectedBounds(0, 0, 10, 10), ProjectedBounds(11, 0, 20, 10)])!, false);
	private static void OverlappingProjectedBounds() => Equal((bool) overlaps.Invoke(null, [ProjectedBounds(0, 0, 10, 10), ProjectedBounds(10, 5, 20, 15)])!, true);
	private static object Vector3(float x, float y, float z) => Activator.CreateInstance(vector3Type, x, y, z)!;
	private static void NonFiniteWorldBounds()
	{
		object bounds = Activator.CreateInstance(boundsType, Vector3(float.NaN, 0, 0), Vector3(1, 1, 1))!;
		Equal((bool) finiteBounds.Invoke(null, [bounds])!, false);
	}
	private static void ViewportScalingOverflow()
	{
		object[] args = [Vector3(float.MaxValue, 0.5f, 1), 1920, 1440, null!];
		Equal((bool) scaleViewportPoint.Invoke(null, args)!, false);
	}
	private static void ProjectedSlackOverflow()
	{
		object bounds = ProjectedBounds(0, 0, float.MaxValue, 10);
		object[] args = [bounds, float.MaxValue];
		Equal((bool) expandProjectedBounds.Invoke(null, args)!, false);
	}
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
}
