using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MbStudio.core.Service
{
    public static class GetCrc
    {
        public static ushort Compute(ReadOnlySpan<byte> datas)
        {
            //先全部置1
            ushort crc = 0xffff;
            //循环每个传入的字节
            for (int i = 0; i < datas.Length; i++)
            {
                //第一个字节先异或再右移
                crc ^= datas[i];
                //一个字节8位,进入循环
                for(int j = 0; j < 8; j++)
                {
                    //位与判断最后一个数是否为1，为1则右移异或(1u:u表示无符合)
                    if ((crc & 1u) == 1)
                    {
                        crc = (ushort)(crc >> 1 ^ 0xA001);
                    }
                    //为0就只右移
                    else crc = (ushort)(crc >> 1);
                }
            }
            return crc;
        }
    }
}
