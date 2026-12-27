using Android.Apptests.Aidl;
using Android.OS;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Android.OSTests
{
	[TestClass]
	[TestCategory ("Aidl")]
	public class AidlProxyTests
	{
		[TestMethod]
		public void OnewayMethodUsesOnewayTransaction ()
		{
			using (var binder = new TrackingBinder ())
			using (var proxy = new IAidlProxyTestStub.Proxy (binder)) {
				proxy.SendNotification ();

				Assert.IsNull (binder.Reply, "A one-way Proxy call should not use a reply Parcel.");
				Assert.AreEqual (TransactionFlags.Oneway, binder.Flags, "A one-way Proxy call should use the one-way transaction flag.");
			}
		}

		[TestMethod]
		public void UserDefinedTransactionIds ()
		{
			using (var stub = new TransactionIdStub ())
			using (var proxy = new IAidlTransactionIdTestStub.Proxy (stub)) {
				Assert.AreEqual (7, proxy.Add (3, 4));
				Assert.AreEqual (Binder.InterfaceConsts.FirstCallTransaction + 2, stub.Code, "`add` has ID 2.");

				Assert.AreEqual (-1, proxy.Subtract (3, 4));
				Assert.AreEqual (Binder.InterfaceConsts.FirstCallTransaction + 0, stub.Code, "`subtract` has ID 0.");
			}
		}

		sealed class TransactionIdStub : IAidlTransactionIdTestStub
		{
			public int Code { get; private set; }

			public override int Add (int value1, int value2) => value1 + value2;

			public override int Subtract (int value1, int value2) => value1 - value2;

			protected override bool OnTransact (int code, Parcel data, Parcel reply, int flags)
			{
				Code = code;
				return base.OnTransact (code, data, reply, flags);
			}
		}

		sealed class TrackingBinder : Binder
		{
			public TransactionFlags Flags { get; private set; }
			public Parcel Reply { get; private set; }

			protected override bool OnTransact (int code, Parcel data, Parcel reply, int flags)
			{
				Flags = (TransactionFlags) flags;
				Reply = reply;
				return true;
			}
		}
	}
}
