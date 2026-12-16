#nullable enable

using System.Threading;
using System.Threading.Tasks;
using Microsoft.Android.Sdk.Analysis;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[TestClass]
public class DNAA0003Tests
{
	[TestMethod]
	public async Task ReportsUnsupportedJavaActivatedBaseConstructorArguments ()
	{
		var source = """
			using System;
			using Android.App;
			using Android.Content;
			using Android.Runtime;
			using Android.Util;
			using Android.Views;
			using AndroidX.Fragment.App;
			using Java.Interop;

			class BadFragment() : Fragment{|#0:(Helpers.GetLayout())|} {}

			class BadActivity : Activity
			{
				public BadActivity() : base{|#1:(Helpers.GetLayout())|} {}
			}

			class BadChainedFragment : Fragment
			{
				public BadChainedFragment() : this{|#2:(AppResource.Layout.my_fragment)|} {}
				private BadChainedFragment(int layoutId) : base(layoutId) {}
			}

			class BadCustomView : View
			{
				public BadCustomView(Context context, IAttributeSet attrs) : base{|#3:(context, attrs, Helpers.GetStyle())|} {}
			}

			class ConflictingFragment : Fragment
			{
				public ConflictingFragment() : base{|#4:(AppResource.Layout.my_fragment)|} {}
				public ConflictingFragment(bool empty) : base() {}
			}

			class BadSameSignatureView : View
			{
				public BadSameSignatureView(Context context, IAttributeSet attrs) : base{|#5:(context, null)|} {}
			}

			class BadExportedFragment : Fragment
			{
				[Export]
				public BadExportedFragment() : base{|#6:(AppResource.Layout.my_fragment)|} {}
			}

			class BadExportedNarrowingFragment : Fragment
			{
				[Export]
				public BadExportedNarrowingFragment(int layoutId) : base{|#7:((int)(byte)layoutId)|} {}
			}

			class BadUnregisteredBindingHelperFragment() : Fragment{|#8:("my_fragment")|} {}

			class IntermediateFragmentBase : Fragment
			{
				public IntermediateFragmentBase(int layoutId) : base(layoutId) {}
				protected IntermediateFragmentBase(string tag) : base() {}
			}

			class BadIntermediateConflictFragment : IntermediateFragmentBase
			{
				public BadIntermediateConflictFragment() : base{|#9:(AppResource.Layout.my_fragment)|} {}
				public BadIntermediateConflictFragment(string tag) : base(tag) {}
			}

			class GoodAppFragment() : Fragment(AppResource.Layout.my_fragment)
			{
				public GoodAppFragment(string tag) : this() {}
			}

			class GoodExportedIdentityFragment : Fragment
			{
				[Export]
				public GoodExportedIdentityFragment(int layoutId) : base(layoutId) {}
			}

			class GoodLibFragment() : Fragment(LibResource.Layout.my_fragment) {}

			class GoodCustomView(Context context, IAttributeSet attrs) : View(context, attrs, AppResource.Attribute.my_style)
			{
				public Context CapturedContext => context;
			}

			class GoodReorderedCustomView : View
			{
				public GoodReorderedCustomView(Context context, IAttributeSet attrs)
					: base(defStyleAttr: AppResource.Attribute.my_style, attrs: attrs, context: context) {}
			}

			class GoodOverloadedCustomView : View
			{
				public GoodOverloadedCustomView(Context context, IAttributeSet attrs) : base(context, attrs, AppResource.Attribute.my_style) {}
				public GoodOverloadedCustomView(Context context, int mode) : base(context, mode) {}
			}

			class GoodExportedWithExplicitSuperArgs : Fragment
			{
				[Export(SuperArgumentsString = "0")]
				public GoodExportedWithExplicitSuperArgs() : base(Helpers.GetLayout()) {}
			}

			class GoodActivationFragment : Fragment
			{
				public GoodActivationFragment(IntPtr handle, JniHandleOwnership transfer) : base(handle, transfer) {}
			}

			class GoodViewHolder(View itemView) : ViewHolder(Helpers.WrapView(itemView)) {}

			static class Helpers
			{
				public static int GetLayout() => 1;
				public static int GetStyle() => 2;
				public static View WrapView(View view) => view;
			}

			class AppResource
			{
				public class Layout { public const int my_fragment = 0x7f0b001c; }
				public class Attribute { public const int my_style = 0x7f030001; }
			}

			class LibResource : _Microsoft.Android.Resource.Designer.Resource {}

			namespace _Microsoft.Android.Resource.Designer
			{
				public class Resource
				{
					public class Layout { public static int my_fragment => 0x7f0b001c; }
				}
			}

			namespace Java.Lang { public class Object {} }

			namespace Java.Interop
			{
				public class ExportAttribute : Attribute { public string? SuperArgumentsString { get; set; } }
			}

			namespace Android.Runtime
			{
				public enum JniHandleOwnership { DoNotTransfer }
				public class RegisterAttribute : Attribute
				{
					public RegisterAttribute(string name) {}
					public RegisterAttribute(string name, string signature, string connector) {}
					public bool DoNotGenerateAcw { get; set; }
				}
			}
			namespace Android.Content { public class Context : Java.Lang.Object {} }
			namespace Android.Util { public interface IAttributeSet {} }

			namespace Android.Views
			{
				public class View : Java.Lang.Object
				{
					public View(Android.Content.Context context, int mode) {}
					public View(Android.Content.Context context, Android.Util.IAttributeSet attrs) {}
					public View(Android.Content.Context context, Android.Util.IAttributeSet attrs, int defStyleAttr) {}
				}
			}

			namespace Android.App
			{
				public class Activity : Java.Lang.Object
				{
					public Activity() {}
					public Activity(int contentLayoutId) {}
				}
			}

			namespace AndroidX.Fragment.App
			{
				[Android.Runtime.Register("androidx/fragment/app/Fragment", DoNotGenerateAcw = true)]
				public class Fragment : Java.Lang.Object
				{
					[Android.Runtime.Register(".ctor", "()V", "")]
					public Fragment() {}
					[Android.Runtime.Register(".ctor", "(I)V", "")]
					public Fragment(int contentLayoutId) {}
					public Fragment(string bindingHelper) : this(bindingHelper.Length) {}
					protected Fragment(IntPtr handle, Android.Runtime.JniHandleOwnership transfer) {}
				}
			}

			class ViewHolder : Java.Lang.Object
			{
				public ViewHolder(Android.Views.View itemView) {}
			}
			""";

		var test = new CSharpAnalyzerTest<BaseConstructorArgumentsAnalyzer, DefaultVerifier> {
			ReferenceAssemblies = CSharpVerifierHelper.DefaultReferenceAssemblies,
			TestCode = source,
			ExpectedDiagnostics = {
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (0).WithArguments ("BadFragment"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (1).WithArguments ("BadActivity"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (2).WithArguments ("BadChainedFragment"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (3).WithArguments ("BadCustomView"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (4).WithArguments ("ConflictingFragment"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (5).WithArguments ("BadSameSignatureView"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (6).WithArguments ("BadExportedFragment"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (7).WithArguments ("BadExportedNarrowingFragment"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (8).WithArguments ("BadUnregisteredBindingHelperFragment"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (9).WithArguments ("BadIntermediateConflictFragment"),
			},
		};
		await test.RunAsync (CancellationToken.None);
	}
}
