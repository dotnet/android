using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest : BaseTest
	{
		[TestMethod]
		public void JavaSealedClass ()
		{
			var proj = new XamarinAndroidBindingProject {
				AndroidJavaSources = {
					new AndroidItem.AndroidJavaSource ("Shape.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => """
							package com.example;

							public abstract sealed class Shape permits Circle {
								public abstract double area ();
							}
							""",
						Metadata = { { "Bind", "true" } },
					},
					new AndroidItem.AndroidJavaSource ("Circle.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => """
							package com.example;

							public final class Circle extends Shape {
								public double area () { return 1; }
							}
							""",
						Metadata = { { "Bind", "true" } },
					},
				},
			};
			// Java `sealed` classes need Java 17.
			proj.SetProperty ("JavacSourceVersion", "17");
			proj.SetProperty ("JavacTargetVersion", "17");

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var shape = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Com.Example.Shape.cs")));
			Assert.Contains ("public closed partial class Shape : global::Java.Lang.Object", shape);
			Assert.Contains ("internal partial class ShapeInvoker : Shape", shape);
		}
	}
}
