using MbStudio.core.Interface;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MbStudio.core.Service
{
    public class FakeTransport : IModbusTransport
    {
        private byte[] _pending = Array.Empty<byte>();
        private int _cursor;
        private bool _open;
        private readonly int _maxPerRead;

        public FakeTransport(int maxPerRead = int.MaxValue) => _maxPerRead = maxPerRead;

        public bool IsOpen => _open;

        public void Open()
        {
            _open = true;
            _cursor = 0;
            _pending = Array.Empty<byte>();
        }

        public void Close() => _open = false;

        public void Write(ReadOnlySpan<byte> data)
        {
            if (!_open) throw new InvalidOperationException("transport 未打开");

            _pending = data.ToArray();
            _cursor = 0;
        }

        public int Read(Span<byte> buffer)
        {
            if (!_open) throw new InvalidOperationException("transport 未打开");

            int remain = _pending.Length - _cursor;
            int n = Math.Min(Math.Min(remain, buffer.Length), _maxPerRead);

            _pending.AsSpan(_cursor, n).CopyTo(buffer);
            _cursor += n;
            return n;
        }

        public void Dispose() => Close();
    }
}
