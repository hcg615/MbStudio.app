using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MbStudio.core.Service
{
    public class ModbusFrame
    {
        //判断从站地址是否正确
        public bool IsException { get; }
        //异常码
        public byte ExceptionCode { get; }
        //正确数据
        public ushort[] Register { get; }
        public ModbusFrame(bool isException, byte exceptionCode, ushort[] register)
        {
            IsException = isException;
            ExceptionCode = exceptionCode;
            Register = register;
        }
    }
}
