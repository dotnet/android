using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	[TestClass]
	public class KotlinFlowTests
	{
		// In a real build, these types come from the Kotlin standard library and kotlinx.coroutines bindings.
		const string Dependencies = """
			<package name='java.lang' jni-name='java/lang'>
				<class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
			</package>
			<package name='kotlin' jni-name='kotlin'>
				<class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='Unit' static='false' visibility='public' jni-signature='Lkotlin/Unit;' />
			</package>
			<package name='kotlin.coroutines' jni-name='kotlin/coroutines'>
				<interface abstract='true' deprecated='not deprecated' final='false' name='Continuation' static='false' visibility='public' jni-signature='Lkotlin/coroutines/Continuation;' />
				<interface abstract='true' deprecated='not deprecated' final='false' name='CoroutineContext' static='false' visibility='public' jni-signature='Lkotlin/coroutines/CoroutineContext;' />
				<class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='EmptyCoroutineContext' static='false' visibility='public' jni-signature='Lkotlin/coroutines/EmptyCoroutineContext;' />
			</package>
			<package name='kotlin.coroutines.intrinsics' jni-name='kotlin/coroutines/intrinsics'>
				<class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='IntrinsicsKt' static='false' visibility='public' jni-signature='Lkotlin/coroutines/intrinsics/IntrinsicsKt;' />
			</package>
			<package name='kotlinx.coroutines.flow' jni-name='kotlinx/coroutines/flow'>
				<interface abstract='true' deprecated='not deprecated' final='false' name='Flow' static='false' visibility='public' jni-signature='Lkotlinx/coroutines/flow/Flow;'>
					<typeParameters><typeParameter name='T' /></typeParameters>
				</interface>
				<interface abstract='true' deprecated='not deprecated' final='false' name='SharedFlow' static='false' visibility='public' jni-signature='Lkotlinx/coroutines/flow/SharedFlow;'>
					<typeParameters><typeParameter name='T' /></typeParameters>
					<implements name='kotlinx.coroutines.flow.Flow' name-generic-aware='kotlinx.coroutines.flow.Flow&lt;T&gt;' jni-type='Lkotlinx/coroutines/flow/Flow;' />
				</interface>
				<interface abstract='true' deprecated='not deprecated' final='false' name='StateFlow' static='false' visibility='public' jni-signature='Lkotlinx/coroutines/flow/StateFlow;'>
					<typeParameters><typeParameter name='T' /></typeParameters>
					<implements name='kotlinx.coroutines.flow.SharedFlow' name-generic-aware='kotlinx.coroutines.flow.SharedFlow&lt;T&gt;' jni-type='Lkotlinx/coroutines/flow/SharedFlow;' />
				</interface>
				<interface abstract='true' deprecated='not deprecated' final='false' name='FlowCollector' static='false' visibility='public' jni-signature='Lkotlinx/coroutines/flow/FlowCollector;' />
			</package>
			""";

		const string Api = """
			<package name='example' jni-name='example'>
				<class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='Repository' static='false' visibility='public' jni-signature='Lexample/Repository;'>
					<method abstract='false' deprecated='not deprecated' final='true' name='numbers' native='false' return='kotlinx.coroutines.flow.Flow' jni-return='Lkotlinx/coroutines/flow/Flow;' static='false' synchronized='false' visibility='public' kotlin-flow-element-type='kotlin/Int'>
						<parameter name='count' type='int' jni-type='I' />
					</method>
					<method abstract='false' deprecated='not deprecated' final='true' name='values' native='false' return='kotlinx.coroutines.flow.Flow' jni-return='Lkotlinx/coroutines/flow/Flow;' static='false' synchronized='false' visibility='public' kotlin-flow-element-type='kotlin/Int'>
						<parameter name='values' type='int...' jni-type='[I' />
					</method>
					<method abstract='false' deprecated='not deprecated' final='true' name='getState' native='false' return='kotlinx.coroutines.flow.StateFlow' jni-return='Lkotlinx/coroutines/flow/StateFlow;' static='false' synchronized='false' visibility='public' kotlin-flow-element-type='kotlin/String?' />
				</class>
				<interface abstract='true' deprecated='not deprecated' final='false' name='Store' static='false' visibility='public' jni-signature='Lexample/Store;'>
					<method abstract='true' deprecated='not deprecated' final='false' name='getData' native='false' return='kotlinx.coroutines.flow.Flow' jni-return='Lkotlinx/coroutines/flow/Flow;' static='false' synchronized='false' visibility='public' kotlin-flow-element-type='kotlin/Unit' />
				</interface>
			</package>
			""";

		[TestMethod]
		public void GeneratesAsyncEnumerableWrappersForFlows ()
		{
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"<api>{Dependencies}{Api}</api>").Output;

			// Method: the element type comes from Kotlin metadata.
			Assert.Contains ("public global::System.Collections.Generic.IAsyncEnumerable<int> NumbersAsAsyncEnumerable (int count, global::System.Threading.CancellationToken cancellationToken = default)", output);
			Assert.Contains ("return global::__KotlinCoroutines.AsAsyncEnumerable<int> (Numbers (count), __value => global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__value).IntValue (), cancellationToken);", output);

			// A C# params array must remain the last parameter, so the wrapper accepts it as a regular array.
			Assert.Contains ("public global::System.Collections.Generic.IAsyncEnumerable<int> ValuesAsAsyncEnumerable (int[] values, global::System.Threading.CancellationToken cancellationToken = default)", output);
			Assert.Contains ("Values (values), __value => global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__value).IntValue (), cancellationToken)", output);

			// Property: a `StateFlow` is a `SharedFlow`, which is a `Flow`.
			Assert.Contains ("public global::System.Collections.Generic.IAsyncEnumerable<string> StateAsAsyncEnumerable (global::System.Threading.CancellationToken cancellationToken = default)", output);
			Assert.Contains ("(State, __value => __value?.ToString (), cancellationToken)", output);

			// Interface property: an extension method, and a `Unit` element stays a `Java.Lang.Object`.
			Assert.Contains ("public static global::System.Collections.Generic.IAsyncEnumerable<global::Java.Lang.Object> DataAsAsyncEnumerable (this Example.IStore self, global::System.Threading.CancellationToken cancellationToken = default)", output);
			Assert.Contains ("(self.Data, __value => __value, cancellationToken)", output);
		}
	}
}
