using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	public partial class BindingBuildTest : BaseTest
	{
		[TestMethod]
		public void JavaRecordProperties ()
		{
			var proj = new XamarinAndroidBindingProject {
				AndroidClassParser = "class-parse",
				OtherBuildItems = {
					new AndroidItem.AndroidJavaSource ("Point.java") {
						Encoding = Encoding.ASCII,
						TextContent = () => """
							package com.example;

							public record Point (int x, String label) { }
							""",
						Metadata = {
							{ "Bind", "True" },
						},
					},
				},
			};
			// Java records need Java 16 or later.
			proj.SetProperty ("JavacSourceVersion", "17");
			proj.SetProperty ("JavacTargetVersion", "17");

			using var b = CreateDllBuilder ();
			Assert.IsTrue (b.Build (proj), "Build should have succeeded.");

			var code = File.ReadAllText (b.Output.GetIntermediaryPath (Path.Combine ("generated", "src", "Com.Example.Point.cs")));
			Assert.Contains ("public int X {", code);
			Assert.Contains ("public string Label {", code);
			Assert.Contains ("public void Deconstruct (out int x, out string label)", code);
		}
	}
}
