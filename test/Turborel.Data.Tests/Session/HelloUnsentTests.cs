// Hello that cannot be written, to a server that sent its Error before
// reading Hello and closed, the server's first frame read and its Error the
// failure given [PROTOCOL Opening a connection].

using System;
using System.IO;
using System.Threading.Tasks;
using Turborel.Data.Authentication;
using Turborel.Data.Protocol;
using Turborel.Data.Session;
using Turborel.Data.Tests.Support;
using Xunit;

namespace Turborel.Data.Tests.Session;

/// <summary>Tests of a login whose Hello cannot be written.</summary>
public sealed class HelloUnsentTests
{
    private const string Held = "the database is held: the account is suspended, call support";

    /// <summary>
    /// A server's Error sent before it read Hello, Hello then unwritable, is
    /// the failure given, its SQLSTATE 08T01 and its message exactly the
    /// server's; with no Error first, the failure to write Hello is given,
    /// SQLSTATE 08006.
    /// </summary>
    /// <returns>The task.</returns>
    [Fact]
    [Verifies("[PROTOCOL Opening a connection]")]
    public async Task AnErrorSentBeforeHelloIsGivenWhenHelloCannotBeWritten()
    {
        byte[] error = Wire.Frame('E', Wire.Written(new Failure { SqlCode = -919, SqlState = "08T01", Message = Held }.Write));
        TurborelException refused = await OpeningAsync(error);
        Assert.Equal(("08T01", -919, Held), (refused.SqlState, refused.SqlCode, refused.Message));

        foreach (byte[] first in new[] { Array.Empty<byte>(), Wire.Frame('G', []) })
        {
            TurborelException unsent = await OpeningAsync(first);
            Assert.Equal("08006", unsent.SqlState);
            Assert.Contains("cannot send", unsent.Message, StringComparison.Ordinal);
        }
    }

    private static Task<TurborelException> OpeningAsync(byte[] sent) =>
        Assert.ThrowsAsync<TurborelException>(() => NativeConnection.OpenAsync(new Closed(sent), "ann", new TrustMechanism(), cancellationToken: TestContext.Current.CancellationToken));

    // A stream to a server that closed, each write failing, its reads giving
    // the bytes it sent first.
    private sealed class Closed(byte[] sent) : Stream
    {
        private readonly MemoryStream _sent = new(sent);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => 0;

        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => _sent.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("the server closed the connection");

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _sent.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
