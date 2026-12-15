using Android.App;
using Android.Content;
using Android.Util;
using Android.Views;
using Android.Widget;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mono.Android_Test.Library;

namespace Xamarin.Android.RuntimeTests
{
	[TestClass]
	public class CustomWidgetTests
	{
		public CustomWidgetTests ()
		{
			// FIXME: https://github.com/dotnet/android/issues/9008
			new Foo ();
		}

		// https://bugzilla.xamarin.com/show_bug.cgi?id=23880
		[TestMethod]
		public void UpperCaseCustomWidget_ShouldNotThrowInflateException ()
		{
			global::Xamarin.Android.UnitTests.AndroidTestAssert.DoesNotThrow (() => {
				var inflater = (LayoutInflater)Application.Context.GetSystemService (Context.LayoutInflaterService);
				inflater.Inflate (Resource.Layout.uppercase_custom, null);
			}, "Regression test for widget with uppercase namespace (bug #23880) failed");
		}

		[TestMethod]
		public void LowerCaseCustomWidget_ShouldNotThrowInflateException ()
		{
			global::Xamarin.Android.UnitTests.AndroidTestAssert.DoesNotThrow (() => {
				var inflater = (LayoutInflater)Application.Context.GetSystemService(Context.LayoutInflaterService);
				inflater.Inflate(Resource.Layout.lowercase_custom, null);
			}, "Regression test for widget with lowercase namespace (bug #23880) failed.");
		}

		[TestMethod]
		public void UpperAndLowerCaseCustomWidget_FromLibrary_ShouldNotThrowInflateException ()
		{
			global::Xamarin.Android.UnitTests.AndroidTestAssert.DoesNotThrow (() => {
				var inflater = (LayoutInflater)Application.Context.GetSystemService (Context.LayoutInflaterService);
				inflater.Inflate (Resource.Layout.upper_lower_custom, null);
			}, "Regression test for widgets with uppercase and lowercase namespace (bug #23880) failed.");
		}
	}

	public class CustomButton : Button
	{
		public CustomButton (Context context) : base (context)
		{
		}

		public CustomButton (Context context, IAttributeSet attributes) : base (context, attributes)
		{
		}
	}
}
