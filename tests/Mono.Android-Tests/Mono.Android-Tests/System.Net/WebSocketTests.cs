using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Tasks;

using Xamarin.Android.NetTests;

namespace System.NetTests
{
	[TestClass]
	public class WebSocketTests
	{
		readonly TestContext testContext;

		public WebSocketTests (TestContext testContext)
		{
			this.testContext = testContext;
		}

		[TestMethod]
		[Timeout (60_000, CooperativeCancellation = true)]
		public async Task TestSocketConnection ()
		{
			const string testMessage = "This is a test!";
			var cancellationToken = testContext.CancellationToken;
			byte[] messageBytes = Encoding.Unicode.GetBytes (testMessage);
			await using var server = LocalWebSocketServer.Start ();
			using var clientWebSocket = new ClientWebSocket ();

			await clientWebSocket.ConnectAsync (server.Uri, cancellationToken);
			await clientWebSocket.SendAsync (messageBytes, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken);

			byte[] buffer = new byte [messageBytes.Length];
			int received = 0;
			while (received < buffer.Length) {
				var result = await clientWebSocket.ReceiveAsync (buffer.AsMemory (received), cancellationToken);
				Assert.AreNotEqual (WebSocketMessageType.Close, result.MessageType, "The server closed the connection before echoing the message.");
				received += result.Count;
			}

			await clientWebSocket.CloseAsync (WebSocketCloseStatus.NormalClosure, "", cancellationToken);
			Assert.AreEqual (testMessage, Encoding.Unicode.GetString (buffer));
			server.AssertNoUnhandledExceptions ();
		}
	}
}
