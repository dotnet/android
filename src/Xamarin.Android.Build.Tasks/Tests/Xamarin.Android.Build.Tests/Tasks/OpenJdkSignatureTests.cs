using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Build.Framework;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xamarin.Installer.Build.Tasks;
using Xamarin.ProjectTools;

namespace Xamarin.Android.Build.Tests
{
	[TestClass]
	[DoNotParallelize]
	public class OpenJdkSignatureTests
	{
		static readonly byte [] archiveBytes = Encoding.UTF8.GetBytes ("OpenJDK archive test contents");
		// Fixed OpenPGP test vectors for archiveBytes; no private key is needed to test verification.
		static readonly byte [] publicKey = Convert.FromBase64String (
			"xv8AAAENBAAAAAABCADaR9jr6dqUHiKnkBAiR83IXYbt1c4+xndBhOG/xel2K3etyq0fnb+qDP/2r5VUe0lhFQCIytQ14zuxx7MPYsiAI/JtjlnSt8oMkl1wi+ivHO6x0YX+zQkmZt/4rmIfD7R/AjNIFskgB7fQ4dnbsb2lavWv/W1pOUrSirgIlR2eYTz3a5CKWSLPt9YeOS5FRZCs887w3M5HEzUqaeWqXshl71Dg57HvVrLgMAlDFl9vrQnHNdP/Ei7I8+ea0KerfoqwijTb9Lbgmj0SYUwGlu9bh0WpXN6FrWPQqtgsc4x7a+SbEO3x6tXZjqyLE6OgPpGgT/AEz49Bw0tlxT89hR0JABEBAAE=");
		static string publicKeyHash;

		[ClassInitialize]
		public static void HashPublicKey (TestContext context)
		{
			using (var hash = SHA256.Create ())
				publicKeyHash = Convert.ToHexString (hash.ComputeHash (publicKey));
		}

		byte [] Signature (int algorithm = 8, bool oldFormat = false)
		{
			var body = algorithm switch {
				8 => "BAABCAAGBQIAAAAAAADG9Af8C/pa69RUj93HM/4PqypiepWll5n45whbmQcDxCLmTYN6hiHJA+wrJfFYgWUhyrfi5K4N2SR9Fhby/8opidTZhUdnfj5PakoDFU9oarlngpwOgYiZRN9XrH8Nnk1YBM7f/P+nWqe77nFmyliIrZQsJ4G5lodelibIjf/e8EITCRZOm30ewbmcxBkGpWWAEn2CUbWHxl61ux51O8kF6SbViCIqkDZaDquJCEQodW9TsNvN32qW2I0kiqMp6NkD+2Tw6KIJxY0oHpCSFaQkoqOk/tDP9nTHBkTdhVxLspA8PAemVkXwP1makVtyffascKsMVprkZaN+ZK/0IxHBaZ/jhg==",
				9 => "BAABCQAGBQIAAAAAAABwlgf/Z4pnTmtUGpwELPmVjAAPI9auvTFPG4ciNpSSYYTnnA7qJaT+Fe9ft5KndUbNPWpFkPlY8SK84r2GC+IENAoQZu2VHIf+kRIyRNPws0cfcrxEDR9axE6Fc3EL0yRQW1AY42K2lECoYgV3N032TR5C29gCM/WQqJs9COkoXPgTkYGqBAzBjQ3zkPXO7FWgsjVxsFXMynbJHbJyHOAe6obN+cEZ0L67H3iu9fvZQXtx0BNtwAWF6vJVonuCa7jHHSn4O8U/1CkpHy9GmCwnHAON9bxK/CpgyAQmVk/HtAm0g4tAhLgAsCXOLpD0n/ujcYABYvhAo+qORUVMUoA/E4KUbQ==",
				10 => "BAABCgAGBQIAAAAAAAC8fAgA1Ls0fWd2+1UQf6Ln0Sne5tSeSFNrEcXT7aj7ndlOnjlViuJmS+n+wC0xKhi/4jRPx5iRI/zfEpx/vlJ6WtsrBIX2Y4XwVydVWGumhe/jQCrcBUKS5lEtxIWxMd+QhUaJ6T3U/nIpaGCypL868PGqNKsvfxF1pEcSW4Qrp1rIsGHOH6G1PZ8geUrGX9PW/v9dzXlawt7Dylcu1E9nCLoJr0JBZS1nsQbMf2U/bRwdvYv4QemGRAU2M21UNTbuk46btKeh83ZY9Bn+vhPUqP5DzWpfqwmWYccn9D0KbH16a2VbQda5JJFAeeF3rnbXY/EGKQLnORD5meXhVe7tCp3Mbw==",
				_ => throw new ArgumentOutOfRangeException (nameof (algorithm)),
			};
			return Packet (2, Convert.FromBase64String (body), oldFormat);
		}

		void Verify (byte [] contents, byte [] signature, byte [] key = null, string trustedHash = null, CancellationToken cancellationToken = default)
		{
			using (var archive = new MemoryStream (contents))
				OpenJdkSignatureVerifier.Verify (archive, signature, key ?? publicKey, trustedHash ?? publicKeyHash, cancellationToken);
		}

		[TestMethod]
		[DataRow (8, false)]
		[DataRow (9, false)]
		[DataRow (10, false)]
		[DataRow (8, true)]
		public void ValidSignature (int algorithm, bool oldFormat)
		{
			Verify (archiveBytes, Signature (algorithm, oldFormat));
		}

		[TestMethod]
		public void ArmoredSignatureAndKey ()
		{
			Verify (archiveBytes, Armor (Signature (), "SIGNATURE"), Armor (publicKey, "PUBLIC KEY BLOCK"));
		}

		[TestMethod]
		public void ChangedSignature ()
		{
			var changed = Signature ();
			changed [changed.Length - 1] ^= 1;
			Assert.ThrowsExactly<InvalidDataException> (() => Verify (archiveBytes, changed));
		}

		[TestMethod]
		public void ChangedSignedMetadata ()
		{
			var changed = Signature ();
			changed [14] ^= 1;
			Assert.ThrowsExactly<InvalidDataException> (() => Verify (archiveBytes, changed));
		}

		[TestMethod]
		public void UntrustedKey ()
		{
			Assert.ThrowsExactly<InvalidDataException> (() => Verify (archiveBytes, Signature (), trustedHash: OpenJdkSignatureVerifier.PublicKeySha256));
		}

		[TestMethod]
		public void WrongRsaKey ()
		{
			using (var other = RSA.Create ()) {
				other.KeySize = 2048;
				var parameters = other.ExportParameters (false);
				var key = Packet (6, Join ([4, 0, 0, 0, 0, 1], Integer (parameters.Modulus), Integer (parameters.Exponent)));
				using (var hash = SHA256.Create ())
					Assert.ThrowsExactly<InvalidDataException> (() => Verify (archiveBytes, Signature (), key, Convert.ToHexString (hash.ComputeHash (key))));
			}
		}

		[TestMethod]
		public void MissingSignature ()
		{
			Assert.ThrowsExactly<InvalidDataException> (() => Verify (archiveBytes, []));
		}

		[TestMethod]
		public void WeakHash ()
		{
			var signature = Signature ();
			signature [9] = 2; // SHA-1 hash algorithm.
			var error = Assert.ThrowsExactly<InvalidDataException> (() => Verify (archiveBytes, signature));
			Assert.AreEqual ("Unsupported OpenJDK signature hash algorithm.", error.Message);
		}

		[TestMethod]
		public void CriticalSubpacket ()
		{
			var signature = Signature ();
			signature [13] |= 128; // Critical bit on the signature creation time subpacket.
			var error = Assert.ThrowsExactly<InvalidDataException> (() => Verify (archiveBytes, signature));
			Assert.AreEqual ("Unsupported critical OpenJDK signature subpacket.", error.Message);
		}

		[TestMethod]
		public void MultipleSignatures ()
		{
			var signature = Signature ();
			Assert.ThrowsExactly<InvalidDataException> (() => Verify (archiveBytes, Join (signature, signature)));
		}

		[TestMethod]
		public void RejectTruncatedSignatures ()
		{
			var signature = Signature ();
			for (int length = 0; length < signature.Length; length++) {
				var truncated = new byte [length];
				Buffer.BlockCopy (signature, 0, truncated, 0, length);
				Assert.ThrowsExactly<InvalidDataException> (() => Verify (archiveBytes, truncated), $"Length: {length}");
			}
		}

		[TestMethod]
		public void InvalidPacketLengthsAndTypes ()
		{
			byte [] [] malformed = [
				[194, 224],
				[194, 255, 255, 255, 255, 255],
				[139],
				[195, 0],
				[194, 0],
				[194, 1, 5],
			];
			foreach (var signature in malformed)
				Assert.ThrowsExactly<InvalidDataException> (() => Verify (archiveBytes, signature));
		}

		[TestMethod]
		public void InvalidArmoredSignatures ()
		{
			string [] malformed = [
				"",
				"-----BEGIN PGP SIGNATURE-----",
				"-----BEGIN PGP SIGNATURE-----\nInvalid metadata\n",
				"-----BEGIN PGP SIGNATURE-----\n\nAA==",
				Encoding.ASCII.GetString (Armor (Signature (), "SIGNATURE")) + "extra",
			];
			foreach (var signature in malformed)
				Assert.ThrowsExactly<InvalidDataException> (() => Verify (archiveBytes, Encoding.ASCII.GetBytes (signature)));
		}

		[TestMethod]
		[DataRow (0, 5)]
		[DataRow (1, 1)]
		[DataRow (2, 17)]
		public void UnsupportedSignatureFields (int offset, int value)
		{
			var signature = Signature ();
			signature [6 + offset] = (byte) value;
			Assert.ThrowsExactly<InvalidDataException> (() => Verify (archiveBytes, signature));
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public async Task CancelledVerification (bool skip)
		{
			Assert.ThrowsExactly<OperationCanceledException> (() => Verify (archiveBytes, Signature (), cancellationToken: new CancellationToken (true)));
			using (var client = new HttpClient (new SignatureHandler ([], []))) {
				var task = new InstallAndroidDependencies { SkipSignCheck = skip };
				await Assert.ThrowsAsync<OperationCanceledException> (async () => await task.VerifyJavaArchiveAsync (client, new Archive (), new CancellationToken (true)));
			}
		}

		[TestMethod]
		public void OversizedRentedArchiveBufferUsesFullCapacity ()
		{
			var pool = new TrackingBufferPool ();
			using (var archive = new FullBufferReadCheckingStream (archiveBytes))
				OpenJdkSignatureVerifier.Verify (archive, Signature (), publicKey, publicKeyHash, CancellationToken.None, pool);
			Assert.IsTrue (pool.Returned);
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void HttpTimeoutReportsVerificationError (bool keyRequest)
		{
			var handler = new BlockingVerificationHandler (keyRequest);
			using (var client = new HttpClient (handler) { Timeout = TimeSpan.FromMilliseconds (100) }) {
				var engine = CreateBuildEngine ();
				var task = new VerificationTask {
					BuildEngine = engine,
					Client = client,
					Archive = new Archive () { Url = new Uri ("https://example.test/jdk.zip") },
				};
				Assert.IsFalse (task.Execute ());
				Assert.IsTrue (handler.Blocked);
				Assert.IsFalse (task.CancellationToken.IsCancellationRequested, "The HTTP timeout must not cancel the caller's token.");
				Assert.AreEqual (1, engine.Errors.Count);
				Assert.AreEqual ("XA5305", engine.Errors [0].Code);
				Assert.IsEmpty (engine.Warnings);
			}
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public async Task CallerCancellationDuringVerificationPropagates (bool keyRequest)
		{
			using (var source = new CancellationTokenSource ()) {
				var handler = new BlockingVerificationHandler (keyRequest, source.Cancel);
				using (var client = new HttpClient (handler) { Timeout = Timeout.InfiniteTimeSpan }) {
					var engine = CreateBuildEngine ();
					var task = new InstallAndroidDependencies { BuildEngine = engine };
					var archive = new Archive () { Url = new Uri ("https://example.test/jdk.zip") };
					await Assert.ThrowsAsync<OperationCanceledException> (async () => await task.VerifyJavaArchiveAsync (client, archive, source.Token));
					Assert.IsTrue (handler.Blocked);
					Assert.IsTrue (source.IsCancellationRequested);
					Assert.IsEmpty (engine.Errors);
				}
			}
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void RentedArchiveBufferIsReturnedOnFailureOrCancellation (bool cancel)
		{
			var contents = (byte []) archiveBytes.Clone ();
			contents [0] ^= 1;
			var pool = new TrackingBufferPool ();
			using (var source = new CancellationTokenSource ())
			using (var archive = new FullBufferReadCheckingStream (contents, cancel ? source.Cancel : null)) {
				if (cancel)
					Assert.ThrowsExactly<OperationCanceledException> (() => OpenJdkSignatureVerifier.Verify (archive, Signature (), publicKey, publicKeyHash, source.Token, pool));
				else
					Assert.ThrowsExactly<InvalidDataException> (() => OpenJdkSignatureVerifier.Verify (archive, Signature (), publicKey, publicKeyHash, source.Token, pool));
			}
			Assert.IsTrue (pool.Returned);
		}

		[TestMethod]
		[DataRow (0)]
		[DataRow (4096 + 19)]
		[DataRow (64 * 1024)]
		public async Task OversizedRentedDownloadBufferReturnsOnlyContentBytes (int length)
		{
			var contents = new byte [length];
			for (int i = 0; i < contents.Length; i++)
				contents [i] = (byte) i;
			var pool = new TrackingBufferPool ();
			var handler = new SignatureHandler ([], []) {
				ResponseStream = new FullBufferReadCheckingStream (contents, maximumBytesPerRead: 2048),
			};
			using (var client = new HttpClient (handler)) {
				var result = await InstallAndroidDependencies.DownloadVerificationFileAsync (client, new Uri ("https://example.test/jdk.zip.sig"), CancellationToken.None, pool);
				CollectionAssert.AreEqual (contents, result);
			}
			Assert.IsTrue (pool.Returned);
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public async Task RentedDownloadBufferIsReturnedOnFailureOrCancellation (bool cancel)
		{
			var pool = new TrackingBufferPool ();
			using (var source = new CancellationTokenSource ()) {
				var handler = new SignatureHandler ([], []) {
					ResponseStream = new FullBufferReadCheckingStream (new byte [64 * 1024 + 1], cancel ? source.Cancel : null, maximumBytesPerRead: 2048),
				};
				using (var client = new HttpClient (handler)) {
					if (cancel)
						await Assert.ThrowsExactlyAsync<OperationCanceledException> (async () => await InstallAndroidDependencies.DownloadVerificationFileAsync (client, new Uri ("https://example.test/jdk.zip.sig"), source.Token, pool));
					else
						await Assert.ThrowsExactlyAsync<InvalidDataException> (async () => await InstallAndroidDependencies.DownloadVerificationFileAsync (client, new Uri ("https://example.test/jdk.zip.sig"), source.Token, pool));
				}
			}
			Assert.IsTrue (pool.Returned);
		}

		[TestMethod]
		[DataRow (HttpStatusCode.NotFound, false)]
		[DataRow (HttpStatusCode.OK, false)]
		[DataRow (HttpStatusCode.NotFound, true)]
		public void VerificationRequiredUnlessExplicitlySkipped (HttpStatusCode status, bool skip)
		{
			var handler = new SignatureHandler ([], publicKey) { SignatureStatus = status };
			var engine = CreateBuildEngine ();
			bool result = RunVerificationTask (handler, engine, skip);
			Assert.AreEqual (skip, result);
			Assert.AreEqual (skip ? 0 : 1, engine.Errors.Count);
			Assert.IsEmpty (engine.Warnings);
			if (skip) {
				var message = engine.Messages.Single (entry => entry.Message.Contains ("_SkipSignCheck=true"));
				Assert.AreEqual (MessageImportance.High, message.Importance);
				Assert.Contains ("signature verification was skipped", message.Message);
				Assert.IsEmpty (handler.Requests, "The bypass must not request a signature or key.");
			} else {
				Assert.AreEqual ("XA5305", engine.Errors [0].Code);
				Assert.AreEqual ("https://example.test/jdk.tar.gz.sig?token=test", handler.Requests [0].AbsoluteUri);
			}
		}

		[TestMethod]
		public void KeyUnavailable ()
		{
			var handler = new SignatureHandler (Signature (), publicKey) {
				KeyStatus = HttpStatusCode.NotFound,
			};
			var engine = CreateBuildEngine ();
			Assert.IsFalse (RunVerificationTask (handler, engine));
			Assert.AreEqual (2, handler.Requests.Count);
			Assert.AreEqual (OpenJdkSignatureVerifier.PublicKeyUrl, handler.Requests [1].AbsoluteUri);
			Assert.AreEqual ("XA5305", engine.Errors [0].Code);
			Assert.IsEmpty (engine.Warnings);
		}

		[TestMethod]
		[DataRow (null)]
		[DataRow ("")]
		[DataRow ("https://example.test/openjdk.asc")]
		public void PublicKeyUrlUsesDefaultOrOverrideWithoutChangingTrust (string publicKeyUrl)
		{
			var expectedUrl = string.IsNullOrEmpty (publicKeyUrl) ? OpenJdkSignatureVerifier.PublicKeyUrl : publicKeyUrl;
			var handler = new SignatureHandler (Signature (), publicKey) { KeyUrl = expectedUrl };
			var engine = CreateBuildEngine ();
			Assert.IsFalse (RunVerificationTask (handler, engine, publicKeyUrl: publicKeyUrl));
			Assert.AreEqual (2, handler.Requests.Count);
			Assert.AreEqual (expectedUrl, handler.Requests [1].AbsoluteUri);
			Assert.AreEqual ("XA5305", engine.Errors [0].Code);
			Assert.Contains ("does not match the trusted SHA-256 hash", engine.Errors [0].Message);
			Assert.IsEmpty (engine.Warnings);
		}

		[TestMethod]
		[DataRow ("relative/key.asc")]
		[DataRow ("file:///tmp/key.asc")]
		public void InvalidPublicKeyUrlFailsWithoutFallback (string publicKeyUrl)
		{
			var handler = new SignatureHandler (Signature (), publicKey);
			var engine = CreateBuildEngine ();
			Assert.IsFalse (RunVerificationTask (handler, engine, publicKeyUrl: publicKeyUrl));
			Assert.AreEqual ("XA5305", engine.Errors [0].Code);
			Assert.IsEmpty (handler.Requests);
		}

		[TestMethod]
		public void EmptySigningKeyHashUsesBuiltInDefault ()
		{
			var handler = new SignatureHandler (Signature (), publicKey);
			var engine = CreateBuildEngine ();
			Assert.IsFalse (RunVerificationTask (handler, engine, publicKeySha256: ""));
			Assert.AreEqual ("XA5305", engine.Errors [0].Code);
			Assert.Contains ("does not match the trusted SHA-256 hash", engine.Errors [0].Message);
		}

		[TestMethod]
		[DataRow (null, false)]
		[DataRow ("https://example.test/openjdk.asc", true)]
		public void SigningKeyHashOverrideAuthenticatesConfiguredKey (string publicKeyUrl, bool lowercaseHash)
		{
			var expectedUrl = publicKeyUrl ?? OpenJdkSignatureVerifier.PublicKeyUrl;
			var handler = new SignatureHandler (Signature (), publicKey) { KeyUrl = expectedUrl };
			var engine = CreateBuildEngine ();
			var hash = lowercaseHash ? publicKeyHash.ToLowerInvariant () : publicKeyHash;
			Assert.IsTrue (RunVerificationTask (handler, engine, publicKeyUrl: publicKeyUrl, publicKeySha256: hash));
			Assert.AreEqual (2, handler.Requests.Count);
			Assert.AreEqual (expectedUrl, handler.Requests [1].AbsoluteUri);
			Assert.IsEmpty (engine.Errors);
			Assert.IsEmpty (engine.Warnings);
		}

		[TestMethod]
		public void WrongSigningKeyHashOverrideFailsWithoutFallback ()
		{
			var handler = new SignatureHandler (Signature (), publicKey);
			var engine = CreateBuildEngine ();
			Assert.IsFalse (RunVerificationTask (handler, engine, publicKeySha256: new string ('0', 64)));
			Assert.AreEqual ("XA5305", engine.Errors [0].Code);
			Assert.Contains ("does not match the trusted SHA-256 hash", engine.Errors [0].Message);
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void MalformedSigningKeyHashOverrideFailsBeforeDownload (bool validLength)
		{
			var handler = new SignatureHandler (Signature (), publicKey);
			var engine = CreateBuildEngine ();
			var hash = validLength ? new string ('g', 64) : "ABC";
			Assert.IsFalse (RunVerificationTask (handler, engine, publicKeySha256: hash));
			Assert.AreEqual ("XA5305", engine.Errors [0].Code);
			Assert.Contains ("exactly 64 hexadecimal characters", engine.Errors [0].Message);
			Assert.IsEmpty (handler.Requests);
		}

		[TestMethod]
		public void SigningKeyHashOverrideStillRequiresValidArchiveSignature ()
		{
			var signature = Signature ();
			signature [signature.Length - 1] ^= 1;
			var handler = new SignatureHandler (signature, publicKey);
			var engine = CreateBuildEngine ();
			Assert.IsFalse (RunVerificationTask (handler, engine, publicKeySha256: publicKeyHash));
			Assert.AreEqual ("XA5305", engine.Errors [0].Code);
			Assert.Contains ("archive signature is invalid", engine.Errors [0].Message);
		}

		[TestMethod]
		[DataRow (false)]
		[DataRow (true)]
		public void VerificationDownloadSizeLimit (bool oversizedKey)
		{
			var oversized = new byte [64 * 1024 + 1];
			var handler = new SignatureHandler (oversizedKey ? Signature () : oversized, oversizedKey ? oversized : publicKey);
			var engine = CreateBuildEngine ();
			Assert.IsFalse (RunVerificationTask (handler, engine));
			Assert.AreEqual ("XA5305", engine.Errors [0].Code);
			Assert.Contains ("64 KiB", engine.Errors [0].Message);
		}

		[TestMethod]
		public void BypassDefaultsToFalseAndTargetForwardsPrivateProperty ()
		{
			Assert.IsFalse (new InstallAndroidDependencies ().SkipSignCheck);
			Assert.AreEqual ("", new InstallAndroidDependencies ().OpenJdkPublicKeyUrl);
			Assert.AreEqual ("", new InstallAndroidDependencies ().OpenJdkPublicKeySha256);
			var targets = XDocument.Load (Path.Combine (XABuildPaths.TopDirectory, "src", "Xamarin.Installer.Build.Tasks", "Xamarin.Installer.Common.targets"));
			XNamespace ns = "http://schemas.microsoft.com/developer/msbuild/2003";
			var task = targets.Root.Elements (ns + "Target").Single (target => (string) target.Attribute ("Name") == "InstallAndroidDependencies");
			Assert.AreEqual ("$(_SkipSignCheck)", (string) task.Element (ns + "InstallAndroidDependencies").Attribute ("SkipSignCheck"));
			Assert.AreEqual ("$(_AndroidOpenJdkPublicKeyUrl)", (string) task.Element (ns + "InstallAndroidDependencies").Attribute ("OpenJdkPublicKeyUrl"));
			Assert.AreEqual ("$(_AndroidOpenJdkPublicKeySha256)", (string) task.Element (ns + "InstallAndroidDependencies").Attribute ("OpenJdkPublicKeySha256"));
			Assert.IsFalse (targets.Descendants (ns + "_AndroidOpenJdkPublicKeyUrl").Any (), "The private property must remain blank by default.");
			Assert.IsFalse (targets.Descendants (ns + "_AndroidOpenJdkPublicKeySha256").Any (), "The private hash property must remain blank by default.");
		}

		[TestMethod]
		[Ignore ("Downloads a Microsoft OpenJDK archive to verify the production key hash and format reader.")]
		public async Task PublishedMicrosoftArchive ()
		{
			using (var client = new HttpClient { Timeout = TimeSpan.FromMinutes (10) }) {
				var archive = new Archive () {
					Url = new Uri ("https://aka.ms/download-jdk/microsoft-jdk-21.0.8-windows-x64.zip"),
					DownloadedFilePath = Path.GetTempFileName (),
				};
				try {
					using (var response = await client.GetAsync (archive.Url, HttpCompletionOption.ResponseHeadersRead)) {
						response.EnsureSuccessStatusCode ();
						using (var output = File.Create (archive.DownloadedFilePath))
							await response.Content.CopyToAsync (output);
					}
					var engine = CreateBuildEngine ();
					var task = new VerificationTask { BuildEngine = engine, Client = client, Archive = archive };
					Assert.IsTrue (task.Execute (), string.Join (Environment.NewLine, engine.Errors.Select (error => error.Message)));
					Assert.IsTrue (task.Verified);
					Assert.IsEmpty (engine.Errors);
					Assert.IsEmpty (engine.Warnings);
					var key = await client.GetByteArrayAsync (OpenJdkSignatureVerifier.PublicKeyUrl);
					var signature = await client.GetByteArrayAsync (archive.Url.AbsoluteUri + ".sig");
					var handler = new SignatureHandler (signature, key) { KeyUrl = "https://example.test/openjdk.asc" };
					using (var customClient = new HttpClient (handler)) {
						var customUrlTask = new VerificationTask {
							BuildEngine = engine,
							Client = customClient,
							Archive = archive,
							OpenJdkPublicKeyUrl = handler.KeyUrl,
							OpenJdkPublicKeySha256 = OpenJdkSignatureVerifier.PublicKeySha256.ToLowerInvariant (),
						};
						Assert.IsTrue (customUrlTask.Execute (), "The same trusted key must verify when returned by a custom URL.");
						Assert.AreEqual (handler.KeyUrl, handler.Requests [1].AbsoluteUri);
					}
					using (var file = File.OpenWrite (archive.DownloadedFilePath))
						file.WriteByte (0);
					var changed = new VerificationTask { BuildEngine = engine, Client = client, Archive = archive };
					Assert.IsFalse (changed.Execute (), "Changed Microsoft archive contents must be rejected.");
					Assert.AreEqual ("XA5305", engine.Errors [0].Code);
				} finally {
					File.Delete (archive.DownloadedFilePath);
				}
			}
		}

		[TestMethod]
		[DoNotParallelize]
		[Ignore ("Downloads and installs Microsoft OpenJDK through the production dependency task.")]
		public void InstallMicrosoftJdk ()
		{
			var root = Path.Combine (Path.GetTempPath (), "android-jdk-signature-test-" + Guid.NewGuid ().ToString ("N"));
			try {
				var sdkPath = Directory.CreateDirectory (Path.Combine (root, "android-sdk")).FullName;
				var jdkPath = Path.Combine (root, "jdk");
				var dependency = new Microsoft.Build.Utilities.TaskItem ("jdk");
				dependency.SetMetadata ("Version", "21.0.8");
				var engine = CreateBuildEngine ();
				var task = new InstallAndroidDependencies {
					BuildEngine = engine,
					Dependencies = [],
					JavaDependencies = [dependency],
					AndroidSdkPath = sdkPath,
					JavaSdkPath = jdkPath,
				};
				Assert.IsTrue (task.Execute (), string.Join (Environment.NewLine, engine.Errors.Select (error => error.Message)));
				Assert.IsEmpty (engine.Errors);
				Assert.IsEmpty (engine.Warnings);
				Assert.IsTrue (File.Exists (Path.Combine (jdkPath, "release")));
				Assert.Contains ("JAVA_VERSION=\"21.0.8\"", File.ReadAllText (Path.Combine (jdkPath, "release")));
			} finally {
				if (Directory.Exists (root))
					Directory.Delete (root, recursive: true);
			}
		}

		static MockBuildEngine CreateBuildEngine () => new MockBuildEngine (Console.Out, [], [], []);

		static bool RunVerificationTask (SignatureHandler handler, MockBuildEngine engine, bool skip = false, string publicKeyUrl = null, string publicKeySha256 = null)
		{
			using (var client = new HttpClient (handler)) {
				var path = Path.GetTempFileName ();
				try {
					File.WriteAllBytes (path, archiveBytes);
					var task = new VerificationTask {
						BuildEngine = engine,
						Client = client,
						Archive = new Archive () {
							Url = new Uri ("https://example.test/jdk.tar.gz?token=test"),
							DownloadedFilePath = path,
						},
						SkipSignCheck = skip,
						OpenJdkPublicKeyUrl = publicKeyUrl,
						OpenJdkPublicKeySha256 = publicKeySha256,
					};
					bool result = task.Execute ();
					Assert.AreEqual (result, task.Verified);
					return result;
				} finally {
					File.Delete (path);
				}
			}
		}

		static byte [] Integer (byte [] value)
		{
			int first = 0;
			while (value [first] == 0)
				first++;
			int bits = (value.Length - first - 1) * 8;
			for (int high = value [first]; high > 0; high >>= 1)
				bits++;
			var result = new byte [value.Length - first + 2];
			result [0] = (byte) (bits >> 8);
			result [1] = (byte) bits;
			Buffer.BlockCopy (value, first, result, 2, value.Length - first);
			return result;
		}

		static byte [] Packet (int tag, byte [] contents, bool oldFormat = false)
		{
			if (oldFormat)
				return Join ([(byte) (128 | (tag << 2) | 1), (byte) (contents.Length >> 8), (byte) contents.Length], contents);
			return Join ([(byte) (192 | tag), 255, 0, 0, (byte) (contents.Length >> 8), (byte) contents.Length], contents);
		}

		static byte [] Join (params byte [] [] arrays)
		{
			var result = new byte [arrays.Sum (array => array.Length)];
			var destination = result.AsSpan ();
			foreach (var array in arrays) {
				array.AsSpan ().CopyTo (destination);
				destination = destination.Slice (array.Length);
			}
			return result;
		}

		static byte [] Armor (byte [] bytes, string label)
			=> Encoding.ASCII.GetBytes ($"-----BEGIN PGP {label}-----\nVersion: Test\n\n{Convert.ToBase64String (bytes)}\n-----END PGP {label}-----\n");

		sealed class VerificationTask : InstallAndroidDependencies
		{
			public HttpClient Client { get; set; }
			public Archive Archive { get; set; }
			public bool Verified { get; private set; }

			public override async Task RunTaskAsync ()
			{
				Verified = await VerifyJavaArchiveAsync (Client, Archive, CancellationToken);
			}
		}

		sealed class SignatureHandler : HttpMessageHandler
		{
			readonly byte [] signature;
			readonly byte [] key;
			public List<Uri> Requests { get; } = [];
			public HttpStatusCode SignatureStatus { get; set; } = HttpStatusCode.OK;
			public HttpStatusCode KeyStatus { get; set; } = HttpStatusCode.OK;
			public string KeyUrl { get; set; } = OpenJdkSignatureVerifier.PublicKeyUrl;
			public Stream ResponseStream { get; set; }

			public SignatureHandler (byte [] signature, byte [] key)
			{
				this.signature = signature;
				this.key = key;
			}

			protected override Task<HttpResponseMessage> SendAsync (HttpRequestMessage request, CancellationToken cancellationToken)
			{
				Requests.Add (request.RequestUri);
				bool isKey = request.RequestUri.AbsoluteUri == KeyUrl;
				return Task.FromResult (new HttpResponseMessage (isKey ? KeyStatus : SignatureStatus) {
					Content = ResponseStream == null ? new ByteArrayContent (isKey ? key : signature) : new StreamContent (ResponseStream),
				});
			}
		}

		sealed class BlockingVerificationHandler : HttpMessageHandler
		{
			readonly bool keyRequest;
			readonly Action onBlocked;
			public bool Blocked { get; private set; }

			public BlockingVerificationHandler (bool keyRequest, Action onBlocked = null)
			{
				this.keyRequest = keyRequest;
				this.onBlocked = onBlocked;
			}

			protected override async Task<HttpResponseMessage> SendAsync (HttpRequestMessage request, CancellationToken cancellationToken)
			{
				if ((request.RequestUri.AbsoluteUri == OpenJdkSignatureVerifier.PublicKeyUrl) == keyRequest) {
					Blocked = true;
					onBlocked?.Invoke ();
					await Task.Delay (Timeout.Infinite, cancellationToken);
				}
				return new HttpResponseMessage (HttpStatusCode.OK) { Content = new ByteArrayContent ([]) };
			}
		}

		sealed class TrackingBufferPool : ArrayPool<byte>
		{
			byte [] rented;
			public bool Returned { get; private set; }

			public override byte [] Rent (int minimumLength)
			{
				Assert.IsNull (rented);
				rented = new byte [minimumLength + 17];
				Array.Fill (rented, (byte) 0xA5);
				return rented;
			}

			public override void Return (byte [] array, bool clearArray = false)
			{
				Assert.AreSame (rented, array);
				Assert.IsFalse (Returned);
				Returned = true;
				Array.Fill (array, (byte) 0xDD);
			}
		}

		sealed class FullBufferReadCheckingStream : MemoryStream
		{
			readonly Action onRead;
			readonly int maximumBytesPerRead;

			public FullBufferReadCheckingStream (byte [] contents, Action onRead = null, int maximumBytesPerRead = int.MaxValue) : base (contents, writable: false)
			{
				this.onRead = onRead;
				this.maximumBytesPerRead = maximumBytesPerRead;
			}

			public override int Read (byte [] buffer, int offset, int count)
			{
				Assert.AreEqual (buffer.Length - offset, count, "Use the rented buffer's remaining capacity for reads.");
				int read = base.Read (buffer, offset, Math.Min (count, maximumBytesPerRead));
				if (read > 0)
					onRead?.Invoke ();
				return read;
			}

			public override Task<int> ReadAsync (byte [] buffer, int offset, int count, CancellationToken cancellationToken)
			{
				cancellationToken.ThrowIfCancellationRequested ();
				return Task.FromResult (Read (buffer, offset, count));
			}
		}

	}
}
