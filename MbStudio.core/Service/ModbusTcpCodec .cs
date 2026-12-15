using MbStudio.core.Interface;
using System;
using System.Collections.Generic;
using System.IO;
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

        public int HeadLength => 7;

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
            for(int i = 0; i < values.Length; i++)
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
            for(int i = 0; i < value.Length; i++)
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
        private byte[] BuildFrame(byte unitId, byte[] pdu)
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
            if(frame.Length < 9)
            {
                LogManage.Log("Modbus TCP 帧长度不足", LogManage.LogLevel.error);
                throw new InvalidDataException("Modbus TCP 帧长度不足");
            }
            if (frame[2] !=0x00 || frame[3] != 0x00)
            {
                LogManage.Log("Modbus TCP 协议 ID 不是 0", LogManage.LogLevel.error);
                throw new InvalidDataException("Modbus TCP 协议 ID 不是 0");
            }
            int mbapLen = (frame[4] << 8) | frame[5];
            if(mbapLen + 6 != frame.Length)
            {
                LogManage.Log("Modbus TCP 长度字段与实收字节数不符", LogManage.LogLevel.error);
                throw new InvalidDataException("Modbus TCP 长度字段与实收字节数不符");
            }
            if (frame[6] != slaveId)
                throw new InvalidDataException("单元标识符不匹配");
            int func = frame[7];
            if((func & 0x7f) != functionCode)
                throw new InvalidDataException("功能码不匹配");
            if((func & 0x80) != 0)
            {
                if (frame.Length != 9)
                    throw new InvalidDataException("异常帧长度不正确");
                return new ModbusFrame(true, frame[8], Array.Empty<ushort>());
            }
            int byteCount = frame[8];//字节数
            if(mbapLen != 3+byteCount)
                throw new InvalidDataException("数据长度不正确");
            if (func == 1 || func == 2)
            {
                bool[] coils = new bool[byteCount * 8];
                for(int i = 0; i < coils.Length; i++)
                {
                    coils[i] = (frame[9 + i / 8] & (1 << (i % 8))) != 0;
                }
                return new ModbusFrame(false, 0, Array.Empty<ushort>(), coils);
            }
            int count = byteCount / 2;
            ushort[] regs = new ushort[count];
            for(int i = 0; i < count; i++)
            {
                regs[i] = (ushort)(frame[9+i*2] << 8 | frame[10+i*2]);
            }
            return new ModbusFrame(false, 0, regs);
        }

        public int GetTotalLength(ReadOnlySpan<byte> head, ushort quantity)
        {
            int mbapLen = (head[4] << 8 | head[5]);
            return mbapLen + 6;
        }

        public void ValidateWriteResponse(byte[] response, byte slaveId, byte functionCode)
        {
            if(response.Length<9)
                throw new InvalidDataException($"写应答长度不够：{response.Length}.");
            if (response[2] != 0x00 || response[3]!=0x00)
                throw new InvalidDataException("Modbus TCP 协议 ID 不是 0");
            int mbapLen = (response[4] << 8 | response[5]);
            if (mbapLen + 6 != response.Length)
                throw new InvalidDataException("Modbus TCP 长度字段与实收字节数不符");
            if (response[6] != slaveId)
                throw new InvalidDataException($"写类应答单元标识符不对：要 {slaveId}，回 {response[6]}");
            if ((response[7] & 0x7f) != functionCode)
                throw new InvalidDataException($"写类应答功能码不对：要 {functionCode}，回 {response[7]}");
            if ((response[7] & 0x80) != 0)
            {
                if (response.Length != 9)
                    throw new InvalidDataException("异常帧长度不正确");
                throw new ModbusSlaveException(slaveId, functionCode, response[8]);
            }
            if (response.Length != 12)
                throw new InvalidDataException($"写类应答长度不对：要 12，回 {response.Length}");

        }
    }
}
