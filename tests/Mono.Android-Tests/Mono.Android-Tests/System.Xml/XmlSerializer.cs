#nullable enable

using System.Xml.Serialization;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace System.XmlTests {
    public class C {
        [DefaultValue(typeof(C), "c")]
        public Type? T { get; }
    }
    
    [TestClass]
    public class XmlSerializerTest {

        [TestMethod]
        public void TrimmingDefaultValueAttribute ()
        {
            if (RuntimeFeature.IsDynamicCodeSupported)
                CreateSerializer ();
            else
                Assert.Inconclusive ("XML serialization metadata requires runtime code generation.");

            [RequiresDynamicCode ("Tests XML serialization that may require runtime code generation.")]
            [UnconditionalSuppressMessage ("Trimming", "IL2026", Justification = "The test intentionally exercises XML serialization metadata after trimming.")]
            static void CreateSerializer ()
            {
                // Context: https://github.com/dotnet/runtime/issues/109724
                _ = new XmlSerializer (typeof (C));
                _ = new C ().T; // Prevent C.T from being removed by trimming
            }
        }
    }
}
