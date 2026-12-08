using Microsoft.VisualStudio.TestTools.UnitTesting;

using Net.Dot.Android.Test.Sealedtypes;

namespace Java.InteropTests {

	// Uses the Java 17 sealed class `Shape` of the library in tests/Mono.Android-Tests.Gradle.
	// Its binding is a C# `closed` class.
	[TestClass]
	[TestCategory ("JavaSealedClass")]
	public class JavaSealedClassTests {

		[TestMethod]
		public void PermittedSubclasses ()
		{
			Shape circle = new Circle (1);
			Shape square = new Square (2);

			Assert.AreEqual ("circle", Shape.Describe (circle));
			Assert.AreEqual ("square", Shape.Describe (square));
			Assert.AreEqual (System.Math.PI, circle.Area (), 0.0001);
			Assert.AreEqual (4, square.Area ());
		}

		[TestMethod]
		public void NonPublicSubclassUsesInvoker ()
		{
			var point = Shape.Point ();

			Assert.IsNotNull (point);
			Assert.AreEqual ("ShapeInvoker", point.GetType ().Name);
			Assert.AreEqual ("point", Shape.Describe (point));
			Assert.AreEqual (0, point.Area ());
		}

		[TestMethod]
		public void SwitchOnPermittedSubclasses ()
		{
			Assert.AreEqual ("circle 1", Describe (new Circle (1)));
			Assert.AreEqual ("square 2", Describe (new Square (2)));
			Assert.AreEqual ("other", Describe (Shape.Point ()));

			static string Describe (Shape shape) => shape switch {
				Circle c => $"circle {c.Radius}",
				Square s => $"square {s.Side}",
				// Required: the internal ShapeInvoker type is also a subclass of Shape.
				_ => "other",
			};
		}
	}
}
