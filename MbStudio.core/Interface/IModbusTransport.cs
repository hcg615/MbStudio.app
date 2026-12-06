using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MbStudio.core.Interface
{
    public interface IModbusTransport:IDisposable
    {
        bool IsOpen { get; }//串口状态
        void Open();
        void Close();
        void Write(ReadOnlySpan<byte> bytes);
        int Read(Span<byte> datas);
    }
}
