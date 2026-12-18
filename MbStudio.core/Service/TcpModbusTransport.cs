using MbStudio.core.Interface;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace MbStudio.core.Service
{
    public class TcpModbusTransport : IModbusTransport
    {
        private readonly string _host;
        private readonly int _port;
        private readonly int _readTimeoutMs;
        private readonly int _connectTimeoutMs;
        //缓冲区
        private byte[] _readBuffer = new byte[512];

        private TcpClient? _client;
        private NetworkStream? _stream;
        //构造函数
        public TcpModbusTransport(string host,int port,int readTimeoutMs = 500,int connectTimeoutMs = 3000)
        {
            _host = host;
            _port = port;
            _readTimeoutMs = readTimeoutMs;
            _connectTimeoutMs = connectTimeoutMs;
        }
        public bool IsOpen => _client?.Connected ?? false;

        public void Close()
        {
            _stream?.Close();
            _client?.Close();
            _stream = null;
            _client = null;
        }

        public void Dispose()
        {
            try
            {
                _stream?.Close();
                _client?.Close();
            }
            catch (Exception)
            {
                
            }
            finally
            {
                _stream?.Dispose();
                _client?.Dispose();
                _stream = null;
                _client = null;
            }
        }

        public void Open()
        {
            if (IsOpen) return;
            _client = new TcpClient();
            _client.NoDelay = true;
            try
            {
                //_connectTimeoutMs自动释放
                using CancellationTokenSource cts = new(_connectTimeoutMs);
                _client.ConnectAsync(_host,_port,cts.Token).AsTask().GetAwaiter().GetResult();
                _stream = _client.GetStream();
                _stream.ReadTimeout = _readTimeoutMs;
                _stream.WriteTimeout = _readTimeoutMs;
            }
            catch (OperationCanceledException)
            {
                Cleanup();   // 失败也要把半成品扔掉，不然下次 Open 看到残留对象
                throw new TimeoutException($"连接 {_host}:{_port} 超时（{_connectTimeoutMs} ms）");
            }
            catch
            {
                Cleanup();   // 连接被拒（SocketException）、DNS 失败等原样往上抛
                throw;
            }
        }

        private void Cleanup()
        {
            _stream?.Dispose();
            _client?.Dispose();
            _stream = null;
            _client = null;
        }

        public int Read(Span<byte> datas)
        {
            if (_stream is null || _client?.Connected != true)
                throw new InvalidOperationException($"TCP {_host}:{_port} 未连接");

            int n;
            try
            {
                n = _stream.Read(_readBuffer, 0, Math.Min(datas.Length, _readBuffer.Length));
            }
            catch (IOException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.TimedOut })
            {
                // 读超时不等于连接断了，可以重试，不清理
                throw new TimeoutException($"TCP 读超时（{_readTimeoutMs} ms）", ex);
            }
            catch (IOException)
            {
                Cleanup();   // 连接被 reset / 断开
                throw;
            }
            catch (SocketException)
            {
                Cleanup();
                throw;
            }

            if (n == 0)
            {
                Cleanup();   // 对端优雅关闭，EOF
                throw new IOException("对端已关闭连接");
            }

            _readBuffer.AsSpan(0, n).CopyTo(datas);
            return n;
        }


        public void Write(ReadOnlySpan<byte> bytes)
        {
            if (_stream is null || _client?.Connected != true)
                throw new InvalidOperationException($"TCP {_host}:{_port} 未连接");

            try
            {
                _stream.Write(bytes);
            }
            catch (IOException)
            {
                Cleanup();
                throw;
            }
            catch (SocketException)
            {
                Cleanup();
                throw;
            }
        }

    }
}
