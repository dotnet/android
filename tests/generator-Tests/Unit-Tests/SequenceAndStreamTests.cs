using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace generatortests
{
	[TestClass]
	public class SequenceAndStreamTests
	{
		// In a real build, `Sequence` comes from the Kotlin standard library binding, and `Stream` from Mono.Android.
		const string Dependencies = """
			<package name='java.lang' jni-name='java/lang'>
				<class abstract='false' deprecated='not deprecated' final='false' name='Object' static='false' visibility='public' jni-signature='Ljava/lang/Object;' />
				<class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='Integer' static='false' visibility='public' jni-signature='Ljava/lang/Integer;' />
			</package>
			<package name='java.util' jni-name='java/util'>
				<interface abstract='true' deprecated='not deprecated' final='false' name='Iterator' static='false' visibility='public' jni-signature='Ljava/util/Iterator;'>
					<typeParameters><typeParameter name='E' /></typeParameters>
				</interface>
			</package>
			<package name='java.util.stream' jni-name='java/util/stream'>
				<interface abstract='true' deprecated='not deprecated' final='false' name='Stream' static='false' visibility='public' jni-signature='Ljava/util/stream/Stream;'>
					<typeParameters><typeParameter name='T' /></typeParameters>
					<method abstract='true' deprecated='not deprecated' final='false' name='iterator' native='false' return='java.util.Iterator&lt;T&gt;' jni-return='Ljava/util/Iterator;' static='false' synchronized='false' visibility='public' />
					<method abstract='true' deprecated='not deprecated' final='false' name='close' native='false' return='void' jni-return='V' static='false' synchronized='false' visibility='public' />
				</interface>
			</package>
			<package name='kotlin.sequences' jni-name='kotlin/sequences'>
				<interface abstract='true' deprecated='not deprecated' final='false' name='Sequence' static='false' visibility='public' jni-signature='Lkotlin/sequences/Sequence;'>
					<typeParameters><typeParameter name='T' /></typeParameters>
					<method abstract='true' deprecated='not deprecated' final='false' name='iterator' native='false' return='java.util.Iterator&lt;T&gt;' jni-return='Ljava/util/Iterator;' static='false' synchronized='false' visibility='public' />
				</interface>
			</package>
			""";

		[TestMethod]
		public void GeneratesEnumerableWrappersForSequencesAndStreams ()
		{
			var api = """
				<package name='example' jni-name='example'>
					<class abstract='false' deprecated='not deprecated' extends='java.lang.Object' final='true' name='Repository' static='false' visibility='public' jni-signature='Lexample/Repository;'>
						<method abstract='false' deprecated='not deprecated' final='true' name='numbers' native='false' return='kotlin.sequences.Sequence&lt;java.lang.Integer&gt;' jni-return='Lkotlin/sequences/Sequence;' static='false' synchronized='false' visibility='public' kotlin-sequence-element-type='kotlin/Int'>
							<parameter name='count' type='int' jni-type='I' />
						</method>
						<method abstract='false' deprecated='not deprecated' final='true' name='maybeNumbers' native='false' return='kotlin.sequences.Sequence&lt;java.lang.Integer&gt;' jni-return='Lkotlin/sequences/Sequence;' static='false' synchronized='false' visibility='public' />
						<method abstract='false' deprecated='not deprecated' final='true' name='names' native='false' return='java.util.stream.Stream&lt;? extends java.lang.String&gt;' jni-return='Ljava/util/stream/Stream;' static='false' synchronized='false' visibility='public' />
						<method abstract='false' deprecated='not deprecated' final='true' name='counts' native='false' return='java.util.stream.Stream&lt;java.lang.Integer&gt;' jni-return='Ljava/util/stream/Stream;' static='false' synchronized='false' visibility='public' />
						<method abstract='false' deprecated='not deprecated' final='true' name='rows' native='false' return='java.util.stream.Stream&lt;java.lang.Integer[]&gt;' jni-return='Ljava/util/stream/Stream;' static='false' synchronized='false' visibility='public' />
					</class>
					<interface abstract='true' deprecated='not deprecated' final='false' name='Store' static='false' visibility='public' jni-signature='Lexample/Store;'>
						<typeParameters><typeParameter name='T' /></typeParameters>
						<method abstract='true' deprecated='not deprecated' final='false' name='getItems' native='false' return='java.util.stream.Stream&lt;T&gt;' jni-return='Ljava/util/stream/Stream;' static='false' synchronized='false' visibility='public' />
					</interface>
				</package>
				""";
			var output = KotlinInlineClassEndToEndTests.GenerateCSharp ($"<api>{Dependencies}{api}</api>").Output;

			// Kotlin `Sequence<Int>`: the element type comes from Kotlin metadata.
			Assert.Contains ("public global::System.Collections.Generic.IEnumerable<int> NumbersAsEnumerable (int count)", output);
			Assert.Contains ("return global::__Enumerables.AsEnumerable<int> (Numbers (count), __value => global::Android.Runtime.Extensions.JavaCast<global::Java.Lang.Integer> (__value).IntValue ());", output);

			// Without metadata, a `Sequence` can be null, so it gets no wrapper.
			Assert.DoesNotContain ("MaybeNumbersAsEnumerable", output);

			// Java `Stream<T>`: the element type comes from the generic return type, and can be null.
			Assert.Contains ("public global::System.Collections.Generic.IEnumerable<string> NamesAsEnumerable ()", output);
			Assert.Contains ("(() => Names (), __value => __value?.ToString ());", output);
			Assert.Contains ("public global::System.Collections.Generic.IEnumerable<int?> CountsAsEnumerable ()", output);
			Assert.Contains ("public global::System.Collections.Generic.IEnumerable<global::Java.Lang.Object> RowsAsEnumerable ()", output);

			// Interface property: an extension method, and a type parameter element stays a `Java.Lang.Object`.
			Assert.Contains ("public static global::System.Collections.Generic.IEnumerable<global::Java.Lang.Object> ItemsAsEnumerable (this Example.IStore self)", output);
			Assert.Contains ("(() => self.Items, __value => __value);", output);
		}
	}
}
