using MbStudio.core.Interface;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Transactions;

namespace MbStudio.core.Service
{
    public class ModbusTcpCodec : IModbusFrameCodec
    {
        //事务Id
        private int _transactionId;
        public byte[] BuildReadHoldingRegisters(byte slaveId, byte functionCode, ushort startAddress, ushort quantity)
        {
            byte[] frame = new byte[5];
            frame[0] = functionCode;
            frame[1] = (byte)(startAddress >> 8);
            frame[2] = (byte)(startAddress & 0xff);
            frame[3] = (byte)(quantity >> 8);
            frame[4] = (byte)(quantity & 0xff);
            return BuildFrame(slaveId,frame);
        }

        public byte[] BuildWriteMultipleCoilsRequest(byte slaveId, ushort startAddress, bool[] values)
        {
            if (values.Length < 1 || values.Length > 1968)
            {
                LogManage.Log("0x0F 单次最多写 1968 个线圈", LogManage.LogLevel.error);
                throw new ArgumentOutOfRangeException(nameof(values), "0x0F 单次最多写 1968 个线圈");
            }
            int byteCount = (values.Length + 7) / 8;
            byte[] frame = new byte[6+byteCount];
            frame[0] = 0x0f;
            frame[1] = (byte)(startAddress >> 8);
            frame[2] = (byte)(startAddress & 0xff);
            frame[3] = (byte)(values.Length >> 8);
            frame[4] = (byte)(values.Length & 0xff);
            frame[5] = (byte)byteCount;
            for(int i = 0; i < byteCount; i++)
            {
                if (values[i])
                {
                    frame[6 + i / 8] |= (byte)(1 << (i % 8));
                }
            }
            return BuildFrame(slaveId,frame);
        }

        public byte[] BuildWriteMultipleRequest(byte slaveId, ushort startAddress, ushort[] value)
        {
            if(value.Length<1 || value.Length > 123)
            {
                LogManage.Log("0x10 单次最多写 123 个寄存器", LogManage.LogLevel.error);
                throw new ArgumentOutOfRangeException(nameof(value), "0x10 单次最多写 123 个寄存器");
            }
            int byteCount = value.Length * 2;
            byte[] frame = new byte[6+ byteCount];
            frame[0] = 0x10;
            frame[1] = (byte)(startAddress >> 8);
            frame[2] = (byte)(startAddress & 0xff);
            frame[3] = (byte)(value.Length >> 8);
            frame[4] = (byte)(value.Length & 0xff);
            frame[5] = (byte)byteCount;
            for(int i = 0; i < byteCount; i++)
            {
                frame[6 + i * 2] = (byte)(value[i] >> 8);
                frame[7 + i * 2] = (byte)(value[i] & 0xff);
            }
            return BuildFrame(slaveId, frame);
        }

        public byte[] BuildWriteSingleCoilsRequest(byte slaveId, ushort startAddress, bool isOn)
        {
            byte[] frame = new byte[5];
            frame[0] = 0x05;
            frame[1] = (byte)(startAddress >> 8);
            frame[2] = (byte)(startAddress &0xff);
            frame[3] = isOn ? (byte)0xff : (byte)0x00;
            frame[4] = 0x00;
            return BuildFrame(slaveId,frame);
        }

        public byte[] BuildWriteSingleRequest(byte slaveId, ushort startAddress, ushort value)
        {
            byte[] frame = new byte[5];
            frame[0] = 0x06;
            frame[1] = (byte)(startAddress >> 8);
            frame[2] = (byte)(startAddress & 0xff);
            frame[3] = (byte)(value >> 8);
            frame[4] = (byte)(value & 0xff);
            return BuildFrame(slaveId,frame);
        }
        public byte[] BuildFrame(byte unitId, byte[] pdu)
        {
            ushort transId = (ushort)Interlocked.Increment(ref _transactionId);
            byte[] frame = new byte[7 + pdu.Length];
            frame[0] = (byte)(transId >> 8);
            frame[1] = (byte)(transId & 0xff);
            frame[2] = 0x00;
            frame[3] = 0x00;
            int len = 1 + pdu.Length;
            frame[4] = (byte)(len >> 8);
            frame[5] = (byte)(len & 0xff);
            frame[6] = unitId;
            pdu.CopyTo(frame, 7);
            return frame;
        }
        public ModbusFrame Parse(byte[] frame, byte slaveId, byte functionCode)
        {
            throw new NotImplementedException();
        }
    }
}
