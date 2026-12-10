using System.Net;
using System.Net.Sockets;
using System.Text;
using BenchmarkDotNet.Attributes;
using Xamarin.Android.Net;

namespace Xamarin.Android.Benchmarks;

// End-to-end HTTP throughput against an in-process loopback HTTP/1.1 server.
// The server uses managed sockets, so only AndroidMessageHandler's client side goes through Java streams.
// SocketsHttpHandler, the .NET 12 default, is the managed baseline.
[MemoryDiagnoser]
public class AndroidMessageHandlerBenchmarks
{
	const int BodySize = 4 * 1024 * 1024;

	readonly byte [] body = new byte [BodySize];
	readonly LoopbackHttpServer server;
	HttpClient client = new ();

	[Params ("Android", "Sockets")]
	public string Handler { get; set; } = "";

	public AndroidMessageHandlerBenchmarks ()
	{
		for (int i = 0; i < body.Length; i++)
			body [i] = (byte) (i % 251);
		server = new LoopbackHttpServer (body);
	}

	[GlobalSetup]
	public void Setup ()
	{
		client.Dispose ();
#pragma warning disable CS0618 // AndroidMessageHandler is obsolete but still used by apps that opt into it.
		client = new HttpClient (Handler == "Android" ? new AndroidMessageHandler () : new SocketsHttpHandler ());
#pragma warning restore CS0618
		var downloaded = client.GetByteArrayAsync (server.Url).GetAwaiter ().GetResult ();
		if (!downloaded.AsSpan ().SequenceEqual (body))
			throw new InvalidOperationException ("Unexpected download result.");
		if (DownloadCopyToAsync ().GetAwaiter ().GetResult () != BodySize)
			throw new InvalidOperationException ("Unexpected download length.");
		Upload ().GetAwaiter ().GetResult ();
		if (server.LastRequestBodyLength != BodySize)
			throw new InvalidOperationException ("Unexpected upload length.");
	}

	[GlobalCleanup]
	public void Cleanup ()
	{
		client.Dispose ();
		server.Dispose ();
	}

	// Response body streamed through HttpContent.ReadAsStreamAsync () and Stream.CopyToAsync ().
	[Benchmark]
	public async Task<long> DownloadCopyToAsync ()
	{
		using var response = await client.GetAsync (server.Url, HttpCompletionOption.ResponseHeadersRead);
		using var stream = await response.Content.ReadAsStreamAsync ();
		var counter = new CountingStream ();
		await stream.CopyToAsync (counter);
		return counter.Length;
	}

	[Benchmark]
	public Task<byte []> DownloadGetByteArrayAsync () => client.GetByteArrayAsync (server.Url);

	[Benchmark]
	public async Task Upload ()
	{
		using var content = new ByteArrayContent (body);
		using var response = await client.PostAsync (server.Url, content);
		response.EnsureSuccessStatusCode ();
	}

	sealed class CountingStream : Stream
	{
		public override bool CanRead => false;
		public override bool CanSeek => false;
		public override bool CanWrite => true;
		public override long Length => Position;
		public override long Position { get; set; }
		public override void Flush () { }
		public override int Read (byte [] buffer, int offset, int count) => throw new NotSupportedException ();
		public override long Seek (long offset, SeekOrigin origin) => throw new NotSupportedException ();
		public override void SetLength (long value) => throw new NotSupportedException ();
		public override void Write (byte [] buffer, int offset, int count) => Position += count;
		public override void Write (ReadOnlySpan<byte> buffer) => Position += buffer.Length;
		public override ValueTask WriteAsync (ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
		{
			Position += buffer.Length;
			return default;
		}
	}

	// Minimal keep-alive HTTP/1.1 server: GET returns the body; other methods drain the request body.
	sealed class LoopbackHttpServer : IDisposable
	{
		readonly TcpListener listener = new (IPAddress.Loopback, 0);
		readonly byte [] body;
		readonly byte [] getResponseHeader;
		readonly byte [] emptyResponse = Encoding.ASCII.GetBytes ("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n");

		public Uri Url { get; }
		public long LastRequestBodyLength { get; private set; }

		public LoopbackHttpServer (byte [] body)
		{
			this.body = body;
			getResponseHeader = Encoding.ASCII.GetBytes ($"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {body.Length}\r\n\r\n");
			listener.Start ();
			Url = new Uri ($"http://127.0.0.1:{((IPEndPoint) listener.LocalEndpoint).Port}/");
			var thread = new Thread (AcceptLoop) { IsBackground = true };
			thread.Start ();
		}

		public void Dispose () => listener.Stop ();

		void AcceptLoop ()
		{
			while (true) {
				TcpClient client;
				try {
					client = listener.AcceptTcpClient ();
				} catch (SocketException) {
					return;
				} catch (ObjectDisposedException) {
					return;
				}
				var thread = new Thread (() => Serve (client)) { IsBackground = true };
				thread.Start ();
			}
		}

		void Serve (TcpClient client)
		{
			using var _ = client;
			client.NoDelay = true;
			var connection = new Connection (client.GetStream ());
			try {
				while (connection.ReadRequestLine () is string requestLine) {
					LastRequestBodyLength = connection.ReadHeadersAndDrainBody ();
					if (requestLine.StartsWith ("GET ", StringComparison.Ordinal)) {
						connection.Stream.Write (getResponseHeader);
						connection.Stream.Write (body);
					} else {
						connection.Stream.Write (emptyResponse);
					}
				}
			} catch (IOException) {
			} catch (SocketException) {
			}
		}
	}

	sealed class Connection (NetworkStream stream)
	{
		readonly byte [] buffer = new byte [64 * 1024];
		int position, length;

		public NetworkStream Stream => stream;

		public string? ReadRequestLine ()
		{
			string? line;
			while ((line = ReadLine ()) == "") {
			}
			return line;
		}

		public long ReadHeadersAndDrainBody ()
		{
			long contentLength = 0;
			bool chunked = false;
			string? line;
			while (!string.IsNullOrEmpty (line = ReadLine ())) {
				int colon = line.IndexOf (':');
				if (colon < 0)
					continue;
				var name = line.AsSpan (0, colon).Trim ();
				var value = line.AsSpan (colon + 1).Trim ();
				if (name.Equals ("Content-Length", StringComparison.OrdinalIgnoreCase))
					contentLength = long.Parse (value);
				else if (name.Equals ("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) && value.Contains ("chunked", StringComparison.OrdinalIgnoreCase))
					chunked = true;
			}
			if (!chunked) {
				Skip (contentLength);
				return contentLength;
			}
			long total = 0;
			while (true) {
				var sizeLine = ReadLine () ?? throw new EndOfStreamException ();
				int extension = sizeLine.IndexOf (';');
				long size = Convert.ToInt64 (extension < 0 ? sizeLine : sizeLine.Substring (0, extension), 16);
				if (size == 0) {
					while (!string.IsNullOrEmpty (ReadLine ())) {
					}
					return total;
				}
				Skip (size);
				ReadLine ();
				total += size;
			}
		}

		string? ReadLine ()
		{
			var line = new StringBuilder ();
			while (true) {
				if (position == length && !Fill ())
					return line.Length == 0 ? null : line.ToString ();
				var b = buffer [position++];
				if (b == '\n')
					return line.ToString ().TrimEnd ('\r');
				line.Append ((char) b);
			}
		}

		void Skip (long count)
		{
			while (count > 0) {
				if (position == length && !Fill ())
					throw new EndOfStreamException ();
				int n = (int) Math.Min (count, length - position);
				position += n;
				count -= n;
			}
		}

		bool Fill ()
		{
			position = 0;
			length = stream.Read (buffer, 0, buffer.Length);
			return length > 0;
		}
	}
}
