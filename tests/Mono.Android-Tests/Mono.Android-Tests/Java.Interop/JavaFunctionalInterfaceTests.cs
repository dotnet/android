#nullable enable

using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Net.Dot.Android.Test.Java;

namespace Java.InteropTests
{
	[TestClass]
	public class JavaFunctionalInterfaceTests
	{
		[TestMethod]
		public void DelegatesImplementJavaFunctionalInterfaces ()
		{
			using var callbacks = new FunctionalInterfaces ();
			var messages = new List<string?> ();
			Action<Java.Lang.Object?> listener = message => messages.Add (message?.ToString ());

			callbacks.AddListener (listener);
			callbacks.Send ("added");
			// The same delegate maps to the same Java object, so `removeListener` finds it.
			callbacks.RemoveListener (listener);
			callbacks.Send ("removed");

			Assert.AreEqual ("added", string.Join (",", messages));
			Assert.AreEqual (6, callbacks.Transform (value => value * 2, 3));
		}
	}
}
