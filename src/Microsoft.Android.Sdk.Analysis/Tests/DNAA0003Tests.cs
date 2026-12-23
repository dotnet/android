#nullable enable

using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Android.Sdk.Analysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[TestClass]
public class DNAA0003Tests
{
	[TestMethod]
	public async Task ReportsUnsupportedJavaActivatedBaseConstructorArguments ()
	{
		const string externalLibrarySource = """
			using System;

			namespace Java.Lang
			{
				[Android.Runtime.Register("java/lang/Object", DoNotGenerateAcw = true)]
				public class Object
				{
					[Android.Runtime.Register(".ctor", "()V", "")]
					public Object() {}
				}
			}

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
				[Android.Runtime.Register("android/view/View", DoNotGenerateAcw = true)]
				public class View : Java.Lang.Object
				{
					[Android.Runtime.Register(".ctor", "(Landroid/content/Context;I)V", "")]
					public View(Android.Content.Context context, int mode) {}
					[Android.Runtime.Register(".ctor", "(Landroid/content/Context;Landroid/util/AttributeSet;)V", "")]
					public View(Android.Content.Context context, Android.Util.IAttributeSet attrs) {}
					[Android.Runtime.Register(".ctor", "(Landroid/content/Context;Landroid/util/AttributeSet;I)V", "")]
					public View(Android.Content.Context context, Android.Util.IAttributeSet attrs, int defStyleAttr) {}
				}
			}

			namespace Android.App
			{
				[Android.Runtime.Register("android/app/Activity", DoNotGenerateAcw = true)]
				public class Activity : Java.Lang.Object
				{
					[Android.Runtime.Register(".ctor", "()V", "")]
					public Activity() {}
					[Android.Runtime.Register(".ctor", "(I)V", "")]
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

			namespace ExternalLib
			{
				public class ExternalIntermediateFragmentBase : AndroidX.Fragment.App.Fragment
				{
					public ExternalIntermediateFragmentBase() : base() {}
					public ExternalIntermediateFragmentBase(int layoutId) : base(layoutId) {}
					protected ExternalIntermediateFragmentBase(string tag) : base() {}
				}

				public class ExternalExportedFragmentBase : AndroidX.Fragment.App.Fragment
				{
					[Java.Interop.Export(SuperArgumentsString = "p0")]
					public ExternalExportedFragmentBase(int layoutId) : base(layoutId) {}
				}

				[Android.Runtime.Register("com/example/CharSeqBoundFragment", DoNotGenerateAcw = true)]
				public class CharSeqBoundFragment : AndroidX.Fragment.App.Fragment
				{
					[Android.Runtime.Register(".ctor", "()V", "")]
					public CharSeqBoundFragment() {}
					[Android.Runtime.Register(".ctor", "(Ljava/lang/CharSequence;)V", "")]
					public CharSeqBoundFragment(string text) {}
					[Android.Runtime.Register(".ctor", "(Ljava/lang/CharSequence;I)V", "")]
					public CharSeqBoundFragment(string text, int style) {}
				}
			}
			""";

		var baseReferences = await CSharpVerifierHelper.DefaultReferenceAssemblies.ResolveAsync (LanguageNames.CSharp, CancellationToken.None);
		var externalCompilation = CSharpCompilation.Create (
			"ExternalAndroidLib",
			[CSharpSyntaxTree.ParseText (externalLibrarySource)],
			baseReferences,
			new CSharpCompilationOptions (OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
		using var peStream = new MemoryStream ();
		var emitResult = externalCompilation.Emit (peStream);
		Assert.IsTrue (emitResult.Success, string.Join ("\n", emitResult.Diagnostics));
		peStream.Position = 0;

		var source = """
			using System;
			using Android.App;
			using Android.Content;
			using Android.Runtime;
			using Android.Util;
			using Android.Views;
			using AndroidX.Fragment.App;
			using ExternalLib;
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

			class UnfaithfulBaseFragment : Fragment
			{
				public UnfaithfulBaseFragment(int id) : base(42) {}
			}

			class BadDerivedFromUnfaithfulFragment : UnfaithfulBaseFragment
			{
				public BadDerivedFromUnfaithfulFragment() : base{|#10:(7)|} {}
			}

			class BadExternalIntermediateConflictFragment : ExternalIntermediateFragmentBase
			{
				public BadExternalIntermediateConflictFragment() : base{|#11:(AppResource.Layout.my_fragment)|} {}
				public BadExternalIntermediateConflictFragment(string tag) : base(tag) {}
			}

			class BadMutatedParamView(Context context, IAttributeSet attrs) : View{|#12:(context, attrs, AppResource.Attribute.my_style)|}
			{
				Context saved = context = new Context();
			}

			class BadMutatedIdentityView(Context context, IAttributeSet attrs) : View{|#13:(context, attrs)|}
			{
				Context saved = context = new Context();
			}

			class DeepFragment1(int layoutId) : Fragment(layoutId) {}
			class DeepFragment2(int layoutId) : DeepFragment1(layoutId) {}
			class DeepFragment3(int layoutId) : DeepFragment2(layoutId) {}
			class DeepFragment4(int layoutId) : DeepFragment3(layoutId) {}
			class DeepFragment5(int layoutId) : DeepFragment4(layoutId) {}
			class GoodDeepFragment() : DeepFragment5(AppResource.Layout.my_fragment) {}

			class BadExternalUnverifiedFragment() : ExternalIntermediateFragmentBase{|#14:(AppResource.Layout.my_fragment)|} {}

			class CharSeqUnfaithfulMiddle(string text) : CharSeqBoundFragment(text, 1) {}
			class BadCharSeqDerivedFragment() : CharSeqUnfaithfulMiddle{|#15:("x")|} {}

			class CharSeqFaithfulMiddle(string text) : CharSeqBoundFragment(text) {}
			class GoodCharSeqDerivedFragment() : CharSeqFaithfulMiddle("x") {}

			class BadFieldInitLambdaView(Context context, IAttributeSet attrs) : View{|#16:(context, attrs, AppResource.Attribute.my_style)|}
			{
				Action reset = () => GC.KeepAlive(context);
			}

			class FieldInitLambdaBaseFragment(int id) : Fragment(id)
			{
				Action cb = () => GC.KeepAlive(id);
			}
			class BadDerivedFromFieldInitLambdaBase() : FieldInitLambdaBaseFragment{|#17:(AppResource.Layout.my_fragment)|} {}

			class LdargaBaseFragment(int layoutId) : Fragment(layoutId)
			{
				readonly string tag = layoutId.ToString();
			}
			class BadDerivedFromLdargaBase() : LdargaBaseFragment{|#18:(AppResource.Layout.my_fragment)|} {}

			class BadIdentityInvokedLambdaView(Context context, IAttributeSet attrs) : View{|#19:(context, attrs)|}
			{
				int saved = Helpers.Invoke(() => context = new Context());
			}

			class GoodBodyLambdaView : View
			{
				public GoodBodyLambdaView(Context context, IAttributeSet attrs) : base(context, attrs, AppResource.Attribute.my_style)
				{
					Action cb = () => GC.KeepAlive(context);
					GC.KeepAlive(cb);
				}
			}

			class GoodIdentityBodyLambdaView : View
			{
				public GoodIdentityBodyLambdaView(Context context, IAttributeSet attrs) : base(context, attrs)
				{
					Action cb = () => GC.KeepAlive(context);
					GC.KeepAlive(cb);
				}
			}

			class GoodIdentityStoredWriteLambdaView(Context context, IAttributeSet attrs) : View(context, attrs)
			{
				Action reset = () => context = Helpers.NewContext();
			}

			class BadIdentityObjectCreationLambdaView(Context context, IAttributeSet attrs) : View{|#20:(context, attrs)|}
			{
				Helpers.Invoker inv = new Helpers.Invoker(() => context = new Context());
			}

			class BadExportedNonIdentityZeroBaseFragment : Fragment
			{
				[Export]
				public BadExportedNonIdentityZeroBaseFragment(int unused) : base{|#21:()|} {}
			}

			class ExportedSeedBaseFragment : Fragment
			{
				[Export(SuperArgumentsString = "p0")]
				public ExportedSeedBaseFragment(int layoutId, bool flag) : base(layoutId) {}
			}

			class ExportedSeedMiddleFragment : ExportedSeedBaseFragment
			{
				public ExportedSeedMiddleFragment(int layoutId, bool flag) : base(42, false) {}
			}

			class BadExportedSeedLeafFragment() : ExportedSeedMiddleFragment{|#22:(AppResource.Layout.my_fragment, true)|} {}

			class GoodExportedParameterlessFragment : Fragment
			{
				[Export]
				public GoodExportedParameterlessFragment() : base() {}
			}

			class GoodBodyLambdaBaseFragment : Fragment
			{
				public GoodBodyLambdaBaseFragment(int id) : base(id)
				{
					Action cb = () => GC.KeepAlive(id);
					GC.KeepAlive(cb);
				}
			}
			class GoodHomeFromBodyLambdaBaseFragment() : GoodBodyLambdaBaseFragment(AppResource.Layout.my_fragment) {}

			class GoodExternalParameterlessFragment() : ExternalIntermediateFragmentBase() {}

			class BadExternalExportedFragment() : ExternalExportedFragmentBase{|#23:(AppResource.Layout.my_fragment)|}
			{
				public BadExternalExportedFragment(string tag) : this() {}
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
				public static int Invoke(Action action) { action(); return 0; }
				public static Context NewContext() => new Context();

				public sealed class Invoker
				{
					public Invoker(Action action) => action();
				}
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
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (10).WithArguments ("BadDerivedFromUnfaithfulFragment"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (11).WithArguments ("BadExternalIntermediateConflictFragment"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (12).WithArguments ("BadMutatedParamView"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (13).WithArguments ("BadMutatedIdentityView"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (14).WithArguments ("BadExternalUnverifiedFragment"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (15).WithArguments ("BadCharSeqDerivedFragment"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (16).WithArguments ("BadFieldInitLambdaView"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (17).WithArguments ("BadDerivedFromFieldInitLambdaBase"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (18).WithArguments ("BadDerivedFromLdargaBase"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (19).WithArguments ("BadIdentityInvokedLambdaView"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (20).WithArguments ("BadIdentityObjectCreationLambdaView"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (21).WithArguments ("BadExportedNonIdentityZeroBaseFragment"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (22).WithArguments ("BadExportedSeedLeafFragment"),
				DiagnosticResult.CompilerWarning ("DNAA0003").WithLocation (23).WithArguments ("BadExternalExportedFragment"),
			},
		};
		test.TestState.AdditionalReferences.Add (MetadataReference.CreateFromStream (peStream));
		await test.RunAsync (CancellationToken.None);
	}
}
