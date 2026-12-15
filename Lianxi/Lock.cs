using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Lianxi
{
    public class Lock
    {
        private readonly object _lockObj = new object();
        private CancellationTokenSource? _cts;   //判断是否取消
        public void MyMethod()
        {
            lock (_lockObj)
            {
                // 在这里执行需要保护的代码
            }
        }
        //并行+锁
        public Task DoworkAsync()
        {
            return Task.Run(() =>//并行
            {
                lock (_lockObj)
                {

                }
            });
        }

        public async Task LoopAsync(CancellationToken token)//取消令牌
        {
            while (!token.IsCancellationRequested)//还没有请求取消
            {
                try
                {
                    //干活
                    await Task.Delay(1000, token);//延迟1秒
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }


    }
}
