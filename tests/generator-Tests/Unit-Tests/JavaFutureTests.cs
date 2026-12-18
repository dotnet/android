using Microsoft.VisualStudio.TestTools.UnitTesting;
using MonoDroid.Generation;

namespace generatortests
{
	[TestClass]
	public class JavaFutureTests
	{
		const string Api = """
			<api>
			<package name='java.lang' jni-name='java/lang'>
				<class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			</package>
			<package name='example' jni-name='example'>
				<class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='Camera' static='false' visibility='public' jni-signature='Lexample/Camera;'>
					<method abstract='false' deprecated='not deprecated' final='true' name='setZoom' native='false' return='com.google.common.util.concurrent.ListenableFuture&lt;java.lang.Integer&gt;' jni-return='Lcom/google/common/util/concurrent/ListenableFuture;' static='false' synchronized='false' visibility='public'>
						<parameter name='ratio' type='float' jni-type='F' />
					</method>
					<method abstract='false' deprecated='not deprecated' final='true' name='enableTorch' native='false' return='com.google.common.util.concurrent.ListenableFuture&lt;java.lang.Void&gt;' jni-return='Lcom/google/common/util/concurrent/ListenableFuture;' static='false' synchronized='false' visibility='public'>
						<parameter name='torch' type='boolean' jni-type='Z' />
					</method>
					<method abstract='false' deprecated='not deprecated' final='true' name='getName' native='false' return='com.google.common.util.concurrent.ListenableFuture&lt;java.lang.String&gt;' jni-return='Lcom/google/common/util/concurrent/ListenableFuture;' static='false' synchronized='false' visibility='public' />
					<method abstract='false' deprecated='not deprecated' final='true' name='open' native='false' return='java.util.concurrent.CompletableFuture&lt;example.Camera&gt;' jni-return='Ljava/util/concurrent/CompletableFuture;' static='true' synchronized='false' visibility='public' />
					<method abstract='false' deprecated='not deprecated' final='true' name='list' native='false' return='com.google.common.util.concurrent.ListenableFuture&lt;java.util.List&lt;java.lang.String&gt;&gt;' jni-return='Lcom/google/common/util/concurrent/ListenableFuture;' static='false' synchronized='false' visibility='public' />
					<method abstract='false' deprecated='not deprecated' final='true' name='flush' native='false' return='com.google.common.util.concurrent.ListenableFuture&lt;?&gt;' jni-return='Lcom/google/common/util/concurrent/ListenableFuture;' static='false' synchronized='false' visibility='public' />
					<method abstract='false' deprecated='not deprecated' final='true' name='close' native='false' return='com.google.common.util.concurrent.ListenableFuture&lt;java.lang.Void&gt;' jni-return='Lcom/google/common/util/concurrent/ListenableFuture;' static='false' synchronized='false' visibility='public' />
					<method abstract='false' deprecated='not deprecated' final='true' name='closeAsync' native='false' return='void' jni-return='V' static='false' synchronized='false' visibility='public' />
				</class>
				<interface abstract='true' deprecated='not deprecated' final='false' name='Control' static='false' visibility='public' jni-signature='Lexample/Control;'>
					<method abstract='true' deprecated='not deprecated' final='false' name='cancelFocus' native='false' return='com.google.common.util.concurrent.ListenableFuture&lt;java.lang.Void&gt;' jni-return='Lcom/google/common/util/concurrent/ListenableFuture;' static='false' synchronized='false' visibility='public' />
				</interface>
			</package>
			</api>
			""";

		// In a real build, these types come from the Guava `listenablefuture` binding and Mono.Android.
		internal static void AddFutures (CodeGenerationOptions opt)
		{
			opt.SymbolTable.AddType (new InterfaceGen (new GenBaseSupport {
				FullName = "Google.Common.Util.Concurrent.IListenableFuture",
				IsGeneratable = false,
				JavaSimpleName = "ListenableFuture",
				Name = "IListenableFuture",
				Namespace = "Google.Common.Util.Concurrent",
				PackageName = "com.google.common.util.concurrent",
				Visibility = "public",
			}));
			opt.SymbolTable.AddType (new ClassGen (new GenBaseSupport {
				FullName = "Java.Util.Concurrent.CompletableFuture",
				IsGeneratable = false,
				JavaSimpleName = "CompletableFuture",
				Name = "CompletableFuture",
				Namespace = "Java.Util.Concurrent",
				PackageName = "java.util.concurrent",
				Visibility = "public",
			}) { BaseType = "java.lang.Object" });
		}

		[TestMethod]
		public void GeneratesTaskWrappersForFutures ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (Api, addReferences: AddFutures).Output;
			const string Token = "global::System.Threading.CancellationToken cancellationToken = default";

			// The result type comes from the Java type argument, and is nullable.
			Assert.Contains ($"public global::System.Threading.Tasks.Task<int?> SetZoomAsync (float ratio, {Token})", output);
			Assert.Contains ("return global::__JavaFutures.AsTask<int?> (() => SetZoom (ratio), __value => global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__value)?.IntValue (), cancellationToken);", output);

			Assert.Contains ($"public global::System.Threading.Tasks.Task EnableTorchAsync (bool torch, {Token})", output);
			Assert.Contains ("return global::__JavaFutures.AsTask (() => EnableTorch (torch), cancellationToken);", output);

			// A getter is bound as a property.
			Assert.Contains ($"public global::System.Threading.Tasks.Task<string> NameAsync ({Token})", output);
			Assert.Contains ("(() => Name, __value => __value?.ToString (), cancellationToken)", output);

			Assert.Contains ($"public static global::System.Threading.Tasks.Task<Example.Camera> OpenAsync ({Token})", output);
			Assert.Contains ("(() => Open (), __value => global::Android.Runtime.Extensions.JavaCast<Example.Camera> (__value), cancellationToken)", output);

			// Generic types and wildcards stay `Java.Lang.Object`.
			Assert.Contains ($"public global::System.Threading.Tasks.Task<global::Java.Lang.Object> ListAsync ({Token})", output);
			Assert.Contains ($"public global::System.Threading.Tasks.Task<global::Java.Lang.Object> FlushAsync ({Token})", output);

			// `CloseAsync` is already a bound method.
			Assert.DoesNotContain ("Task CloseAsync", output);

			// Interface methods become extension methods.
			Assert.Contains ($"public static global::System.Threading.Tasks.Task CancelFocusAsync (this Example.IControl self, {Token})", output);
			Assert.Contains ("(() => self.CancelFocus (), cancellationToken)", output);
		}

		[TestMethod]
		public void HidesInheritedWrapperForPropertyWithManagedNew ()
		{
			var api = Api.Replace ("</api>", """
				<package name='example2' jni-name='example2'>
					<class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='false' name='Base' static='false' visibility='public' jni-signature='Lexample2/Base;'>
						<method abstract='false' deprecated='not deprecated' final='false' name='getState' native='false' return='com.google.common.util.concurrent.ListenableFuture&lt;java.lang.Void&gt;' jni-return='Lcom/google/common/util/concurrent/ListenableFuture;' static='false' synchronized='false' visibility='public' />
					</class>
					<class abstract='false' deprecated='not deprecated' extends='example2.Base' final='true' name='Derived' static='false' visibility='public' jni-signature='Lexample2/Derived;'>
						<method abstract='false' deprecated='not deprecated' final='true' name='getState' managedOverride='new' native='false' return='com.google.common.util.concurrent.ListenableFuture&lt;java.lang.Void&gt;' jni-return='Lcom/google/common/util/concurrent/ListenableFuture;' static='false' synchronized='false' visibility='public' />
					</class>
				</package>
				</api>
				""");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api, addReferences: AddFutures).Output;

			Assert.Contains ("public new global::System.Threading.Tasks.Task StateAsync (", output);
		}

		[TestMethod]
		public void SkipsWrappersThatDoNotCompile ()
		{
			var api = Api.Replace ("</api>", """
				<package name='example3' jni-name='example3'>
					<class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='Worker' static='false' visibility='public' jni-signature='Lexample3/Worker;'>
						<field deprecated='not deprecated' final='true' name='START_ASYNC' jni-signature='I' static='true' transient='false' type='int' type-generic-aware='int' value='1' visibility='public' volatile='false' />
						<method abstract='false' deprecated='not deprecated' final='true' name='start' native='false' return='com.google.common.util.concurrent.ListenableFuture&lt;java.lang.Void&gt;' jni-return='Lcom/google/common/util/concurrent/ListenableFuture;' static='false' synchronized='false' visibility='public' />
						<method abstract='false' deprecated='not deprecated' final='true' name='item' native='false' return='com.google.common.util.concurrent.ListenableFuture&lt;example3.Worker.Hidden.Item&gt;' jni-return='Lcom/google/common/util/concurrent/ListenableFuture;' static='false' synchronized='false' visibility='public' />
					</class>
					<class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='Worker.Hidden' static='true' visibility='protected' jni-signature='Lexample3/Worker$Hidden;' />
					<class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='Worker.Hidden.Item' static='true' visibility='public' jni-signature='Lexample3/Worker$Hidden$Item;' />
				</package>
				</api>
				""");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api, addReferences: AddFutures).Output;

			// `StartAsync` is already a bound field.
			Assert.Contains ("StartAsync", output);
			Assert.DoesNotContain ("Task StartAsync", output);

			// `Worker.Hidden` is protected, so `Worker.Hidden.Item` cannot be the result type of a public method.
			Assert.Contains ("class Item", output);
			Assert.Contains ("public global::System.Threading.Tasks.Task<global::Java.Lang.Object> ItemAsync (", output);
		}

		[TestMethod]
		public void KeepsErrorDeprecationAndOptIn ()
		{
			var api = Api.Replace ("</api>", """
				<package name='example4' jni-name='example4'>
					<class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='Legacy' static='false' visibility='public' jni-signature='Lexample4/Legacy;'>
						<method abstract='false' deprecated='Use start2.' kotlin-deprecated-level='ERROR' final='true' name='start' native='false' return='com.google.common.util.concurrent.ListenableFuture&lt;java.lang.Void&gt;' jni-return='Lcom/google/common/util/concurrent/ListenableFuture;' static='false' synchronized='false' visibility='public' />
						<method abstract='false' deprecated='not deprecated' kotlin-opt-in='example4.ExperimentalLegacyApi' kotlin-opt-in-message='Preview API.' final='true' name='preview' native='false' return='com.google.common.util.concurrent.ListenableFuture&lt;java.lang.Void&gt;' jni-return='Lcom/google/common/util/concurrent/ListenableFuture;' static='false' synchronized='false' visibility='public' />
					</class>
				</package>
				</api>
				""");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api, addReferences: AddFutures).Output;

			// The wrappers keep the restrictions of the bound methods.
			Assert.Contains ("[global::System.Obsolete (@\"Use start2.\", error: true)]\n\tpublic global::System.Threading.Tasks.Task StartAsync (", output.Replace ("\r\n", "\n"));
			Assert.Contains ("[global::System.Diagnostics.CodeAnalysis.Experimental (\"ExperimentalLegacyApi\", Message = @\"Preview API.\")]\n\tpublic global::System.Threading.Tasks.Task PreviewAsync (", output.Replace ("\r\n", "\n"));
		}

		[TestMethod]
		public void DoesNotWrapFuturesDeclaredInTheSameBinding ()
		{
			var api = Api.Replace ("</api>", """
				<package name='com.google.common.util.concurrent' jni-name='com/google/common/util/concurrent'>
					<interface abstract='true' deprecated='not deprecated' final='false' name='ListenableFuture' static='false' visibility='public' jni-signature='Lcom/google/common/util/concurrent/ListenableFuture;' />
				</package>
				</api>
				""");
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp (api).Output;

			Assert.Contains ("SetZoom (float ratio)", output);
			Assert.DoesNotContain ("__JavaFutures", output);
		}
	}
}
