namespace SimpleTcp;

/// <summary>
/// A connection as a <see cref="Stream"/>, so StreamReader, StreamWriter, CopyTo and friends work on it.
/// Read returns 0 at end of stream (the peer closed); disposing closes the connection gracefully.
/// </summary>
public sealed class TcpStream(TcpConnection connection) : Stream
{
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override bool CanTimeout => true;
    public override int ReadTimeout { get; set; } = Timeout.Infinite;
    public override int WriteTimeout { get; set; } = Timeout.Infinite;

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer) => connection.Receive(buffer, ReadTimeout);

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer) => connection.Send(buffer, WriteTimeout);

    public override void Flush() { } // Send already hands bytes to TCP, which sends as soon as the window allows

    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) connection.Close();
        base.Dispose(disposing);
    }
}
