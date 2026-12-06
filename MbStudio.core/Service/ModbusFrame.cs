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
        //线圈/离散输入（01、02 用）：位打包反解出来的结果
        public bool[] Coils { get; }

        public ModbusFrame(bool isException, byte exceptionCode, ushort[] register)
            : this(isException, exceptionCode, register, Array.Empty<bool>())
        {
        }

        public ModbusFrame(bool isException, byte exceptionCode, ushort[] register, bool[] coils)
        {
            IsException = isException;
            ExceptionCode = exceptionCode;
            Register = register;
            Coils = coils;
        }
    }
}
