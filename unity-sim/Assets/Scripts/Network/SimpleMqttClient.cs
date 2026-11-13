using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace AGV.Network
{
    /// <summary>
    /// Representasi pesan MQTT masuk yang diantrekan secara thread-safe
    /// untuk diproses pada main thread Unity (`Update()`).
    /// </summary>
    public struct MqttIncomingMessage
    {
        public string Topic;
        public string Payload;
        public byte Qos;
        public bool Retain;
    }

    /// <summary>
    /// Klien MQTT 3.1.1 murni C# yang ringan dan thread-safe menggunakan `System.Net.Sockets.TcpClient`
    /// tanpa ketergantungan DLL/NuGet eksternal (Bagian 7 Kontrak Protokol, IF-14..IF-19):
    /// - Mendukung koneksi ke broker (`127.0.0.1:1883`) dengan autentikasi username/password (akun simulator `sim` / `sim123`).
    /// - Mendukung Last Will and Testament (LWT) untuk `<prefix>/conn/hp` (`"offline"`, retained, QoS 1)
    ///   serta otomatis mem-publish `"online"` (retained, QoS 1) saat terhubung.
    /// - Mendukung keep-alive `PINGREQ` / `PINGRESP` dan fitur auto-reconnect.
    /// - Mendukung Publish QoS 0 & QoS 1 (dengan flag `retain`) dan Subscribe multi-topik
    ///   dengan `ConcurrentQueue` yang diproses aman di `Update()` main thread Unity.
    /// </summary>
    public class SimpleMqttClient : MonoBehaviour
    {
        [Header("Konfigurasi Broker MQTT (IF-14, IF-15, IF-18)")]
        public string brokerHost = "127.0.0.1";
        public int brokerPort = 1883;
        public string clientId = "agv1-unity-hp";
        // Akun, topik LWT, dan payload koneksi di bawah ini ditimpa oleh AGVMqttBridge saat Awake
        // (sesuai `topicPrefix` dan kredensial di sana); atur dari AGVMqttBridge, bukan dari sini.
        public string username = "sim";
        public string password = "sim123";
        public ushort keepAliveSeconds = 10;
        public float reconnectIntervalSeconds = 3.0f;
        public bool autoConnectOnStart = true;

        [Header("Last Will & Testament (LWT - IF-18)")]
        public string lwtTopic = "agv/1/conn/hp";
        public string espConnTopic = "agv/1/conn/esp";
        public string lwtOfflinePayload = "{\"v\":1,\"ts\":0,\"seq\":0,\"src\":\"hp\",\"source\":\"sim\",\"status\":\"offline\"}";
        public string onlinePayload = "{\"v\":1,\"ts\":0,\"seq\":1,\"src\":\"hp\",\"source\":\"sim\",\"status\":\"online\"}";
        public string espOnlinePayload = "{\"v\":1,\"ts\":0,\"seq\":1,\"src\":\"esp\",\"source\":\"sim\",\"status\":\"online\"}";
        public bool lwtRetain = true;
        public byte lwtQos = 1;

        [Header("Status Koneksi Runtime")]
        [SerializeField] private bool _isConnected = false;
        public bool IsConnected => _isConnected;
        public string lastStatusMessage = "Disconnected";
        public int receivedMessageCount = 0;
        public int publishedMessageCount = 0;

        // Event main-thread Unity
        public event Action OnConnected;
        public event Action OnDisconnected;
        public event Action<MqttIncomingMessage> OnMessageReceived;

        private TcpClient _tcpClient;
        private NetworkStream _networkStream;
        private Thread _workerThread;
        private volatile bool _shouldRun = false;
        private volatile bool _socketConnected = false;

        private readonly object _writeLock = new object();
        private readonly ConcurrentQueue<MqttIncomingMessage> _incomingQueue = new ConcurrentQueue<MqttIncomingMessage>();
        private readonly ConcurrentQueue<bool> _connectionStateQueue = new ConcurrentQueue<bool>();
        private readonly Dictionary<string, byte> _subscriptions = new Dictionary<string, byte>();
        private ushort _nextPacketId = 1;

        private void Start()
        {
            if (autoConnectOnStart && Application.isPlaying)
            {
                Connect();
            }
        }

        private void OnDestroy()
        {
            Disconnect();
        }

        private void OnApplicationQuit()
        {
            Disconnect();
        }

        private void Update()
        {
            // Proses perubahan status koneksi di main thread Unity
            while (_connectionStateQueue.TryDequeue(out bool connectedState))
            {
                _isConnected = connectedState;
                if (connectedState)
                {
                    lastStatusMessage = $"Connected ({brokerHost}:{brokerPort})";
                    OnConnected?.Invoke();
                }
                else
                {
                    lastStatusMessage = "Disconnected (Reconnecting...)";
                    OnDisconnected?.Invoke();
                }
            }

            // Proses antrean pesan MQTT masuk di main thread Unity
            int processedThisFrame = 0;
            while (processedThisFrame < 100 && _incomingQueue.TryDequeue(out MqttIncomingMessage msg))
            {
                processedThisFrame++;
                receivedMessageCount++;
                try
                {
                    OnMessageReceived?.Invoke(msg);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[SimpleMqttClient] Error saat memproses pesan topik '{msg.Topic}': {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Memulai thread koneksi ke broker MQTT beserta mekanisme auto-reconnect.
        /// </summary>
        public void Connect()
        {
            if (_shouldRun && _workerThread != null && _workerThread.IsAlive)
            {
                return;
            }

            _shouldRun = true;
            _workerThread = new Thread(MqttWorkerLoop)
            {
                Name = "SimpleMqttClient_Worker",
                IsBackground = true
            };
            _workerThread.Start();
        }

        /// <summary>
        /// Memutus koneksi MQTT secara bersih dan menghentikan thread background.
        /// </summary>
        public void Disconnect()
        {
            _shouldRun = false;
            try
            {
                if (_socketConnected && _networkStream != null)
                {
                    // Publikasikan offline sebelum disconnect bersih
                    if (!string.IsNullOrEmpty(lwtTopic))
                    {
                        SendPublishPacketInternal(lwtTopic, lwtOfflinePayload, lwtQos, lwtRetain);
                    }
                    // Kirim paket MQTT DISCONNECT (0xE0, 0x00)
                    lock (_writeLock)
                    {
                        byte[] disc = { 0xE0, 0x00 };
                        _networkStream.Write(disc, 0, disc.Length);
                        _networkStream.Flush();
                    }
                }
            }
            catch
            {
                // Abaikan error saat shutdown socket
            }

            CloseSocketSafe();
            _isConnected = false;
            lastStatusMessage = "Disconnected";
        }

        /// <summary>
        /// Mendaftarkan topik untuk di-subscribe (QoS 0 atau QoS 1).
        /// Jika sudah terhubung, langsung mengirim paket SUBSCRIBE; jika belum, otomatis dikirim saat terhubung.
        /// </summary>
        public void Subscribe(string topicFilter, byte qos = 1)
        {
            if (string.IsNullOrEmpty(topicFilter)) return;
            byte clampedQos = (byte)Mathf.Clamp(qos, 0, 1);

            lock (_subscriptions)
            {
                _subscriptions[topicFilter] = clampedQos;
            }

            if (_socketConnected)
            {
                SendSubscribePacket(new List<KeyValuePair<string, byte>>
                {
                    new KeyValuePair<string, byte>(topicFilter, clampedQos)
                });
            }
        }

        /// <summary>
        /// Mendaftarkan beberapa topik sekaligus dalam satu paket SUBSCRIBE.
        /// </summary>
        public void SubscribeMultiple(IEnumerable<KeyValuePair<string, byte>> topics)
        {
            var batch = new List<KeyValuePair<string, byte>>();
            lock (_subscriptions)
            {
                foreach (var kv in topics)
                {
                    if (string.IsNullOrEmpty(kv.Key)) continue;
                    byte q = (byte)Mathf.Clamp(kv.Value, 0, 1);
                    _subscriptions[kv.Key] = q;
                    batch.Add(new KeyValuePair<string, byte>(kv.Key, q));
                }
            }

            if (_socketConnected && batch.Count > 0)
            {
                SendSubscribePacket(batch);
            }
        }

        /// <summary>
        /// Mem-publish pesan string/JSON ke topik MQTT dengan dukungan QoS 0 / QoS 1 dan flag Retain.
        /// </summary>
        public bool Publish(string topic, string payload, byte qos = 0, bool retain = false)
        {
            if (!_socketConnected || string.IsNullOrEmpty(topic))
            {
                return false;
            }

            bool ok = SendPublishPacketInternal(topic, payload ?? string.Empty, qos, retain);
            if (ok)
            {
                Interlocked.Increment(ref publishedMessageCount);
            }
            return ok;
        }

        // =====================================================================
        // Worker Thread Loop: Connect, LWT, Subscribe, Read Packets, Keep-Alive
        // =====================================================================

        private void MqttWorkerLoop()
        {
            while (_shouldRun)
            {
                try
                {
                    if (TryEstablishConnection())
                    {
                        _socketConnected = true;
                        _connectionStateQueue.Enqueue(true);

                        // 1. Publish status "online" (retained) ke <prefix>/conn/hp dan <prefix>/conn/esp
                        if (!string.IsNullOrEmpty(lwtTopic))
                        {
                            SendPublishPacketInternal(lwtTopic, onlinePayload, lwtQos, lwtRetain);
                        }
                        if (!string.IsNullOrEmpty(espConnTopic))
                        {
                            SendPublishPacketInternal(espConnTopic, espOnlinePayload, 1, true);
                        }

                        // 2. Kirim ulang seluruh daftar topik yang di-subscribe
                        List<KeyValuePair<string, byte>> subsSnapshot;
                        lock (_subscriptions)
                        {
                            subsSnapshot = new List<KeyValuePair<string, byte>>(_subscriptions);
                        }
                        if (subsSnapshot.Count > 0)
                        {
                            SendSubscribePacket(subsSnapshot);
                        }

                        // 3. Jalankan loop baca paket & pengiriman PINGREQ keep-alive
                        RunReceiveAndKeepAliveLoop();
                    }
                }
                catch (Exception)
                {
                    // Koneksi terputus atau broker belum menyala
                }

                bool wasConnected = _socketConnected;
                _socketConnected = false;
                CloseSocketSafe();

                if (wasConnected)
                {
                    _connectionStateQueue.Enqueue(false);
                }

                if (!_shouldRun) break;

                // Tunggu sebelum mencoba auto-reconnect
                int sleepMs = Mathf.Max(500, Mathf.RoundToInt(reconnectIntervalSeconds * 1000f));
                Thread.Sleep(sleepMs);
            }
        }

        private bool TryEstablishConnection()
        {
            CloseSocketSafe();

            _tcpClient = new TcpClient
            {
                NoDelay = true,
                ReceiveTimeout = 5000,
                SendTimeout = 5000
            };

            IAsyncResult ar = _tcpClient.BeginConnect(brokerHost, brokerPort, null, null);
            bool connectedInTime = ar.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(2500));
            if (!connectedInTime || !_tcpClient.Connected)
            {
                CloseSocketSafe();
                return false;
            }
            _tcpClient.EndConnect(ar);
            _networkStream = _tcpClient.GetStream();

            // Bangun paket MQTT 3.1.1 CONNECT (0x10)
            byte[] connectPacket = BuildConnectPacket();
            lock (_writeLock)
            {
                _networkStream.Write(connectPacket, 0, connectPacket.Length);
                _networkStream.Flush();
            }

            // Baca balasan CONNACK (4 byte: 0x20, 0x02, sessionPresent, returnCode)
            int header = _networkStream.ReadByte();
            if (header < 0 || (header >> 4) != 2) // 2 = CONNACK
            {
                CloseSocketSafe();
                return false;
            }

            int remLen = ReadRemainingLength(_networkStream);
            if (remLen < 2)
            {
                CloseSocketSafe();
                return false;
            }

            byte[] connAckBody = ReadExactBytes(_networkStream, remLen);
            byte returnCode = connAckBody[1];
            if (returnCode != 0x00)
            {
                Debug.LogWarning($"[SimpleMqttClient] Broker menolak koneksi MQTT CONNACK returnCode={returnCode}");
                CloseSocketSafe();
                return false;
            }

            return true;
        }

        private void RunReceiveAndKeepAliveLoop()
        {
            DateTime lastPingTime = DateTime.UtcNow;
            DateTime lastRxTime = DateTime.UtcNow;
            double pingIntervalSec = Mathf.Max(2f, keepAliveSeconds * 0.7f);
            // Tanpa paket apa pun (termasuk PINGRESP) selama 2x keep-alive = koneksi setengah-mati.
            // Dulu tidak diperiksa: TcpClient.Connected tetap true dan klien tidak pernah reconnect.
            double rxTimeoutSec = Mathf.Max(6f, keepAliveSeconds * 2f);

            while (_shouldRun && _tcpClient != null && _tcpClient.Connected)
            {
                // 1. Baca seluruh paket yang tersedia di socket buffer
                while (_networkStream != null && _networkStream.DataAvailable)
                {
                    int firstByte = _networkStream.ReadByte();
                    if (firstByte < 0)
                    {
                        throw new IOException("Socket closed by broker.");
                    }

                    int remLen = ReadRemainingLength(_networkStream);
                    byte[] body = remLen > 0 ? ReadExactBytes(_networkStream, remLen) : Array.Empty<byte>();
                    lastRxTime = DateTime.UtcNow;
                    HandleIncomingPacket((byte)firstByte, body);
                }

                if ((DateTime.UtcNow - lastRxTime).TotalSeconds >= rxTimeoutSec)
                {
                    throw new IOException("Tidak ada balasan dari broker (PINGRESP timeout).");
                }

                // 2. Kirim PINGREQ secara berkala sesuai keep-alive
                if ((DateTime.UtcNow - lastPingTime).TotalSeconds >= pingIntervalSec)
                {
                    SendPingReq();
                    lastPingTime = DateTime.UtcNow;
                }

                Thread.Sleep(8);
            }
        }

        private void HandleIncomingPacket(byte fixedHeader, byte[] body)
        {
            int packetType = (fixedHeader >> 4) & 0x0F;

            if (packetType == 3) // PUBLISH (0x30..0x3F)
            {
                bool retain = (fixedHeader & 0x01) != 0;
                byte qos = (byte)((fixedHeader >> 1) & 0x03);

                if (body.Length < 2) return;
                int offset = 0;
                int topicLen = (body[offset] << 8) | body[offset + 1];
                offset += 2;
                if (offset + topicLen > body.Length) return;

                string topic = Encoding.UTF8.GetString(body, offset, topicLen);
                offset += topicLen;

                ushort packetId = 0;
                if (qos > 0)
                {
                    if (offset + 2 > body.Length) return;
                    packetId = (ushort)((body[offset] << 8) | body[offset + 1]);
                    offset += 2;
                }

                int payloadLen = body.Length - offset;
                string payload = payloadLen > 0
                    ? Encoding.UTF8.GetString(body, offset, payloadLen)
                    : string.Empty;

                // Jika QoS 1, kirim balasan PUBACK (0x40) ke broker
                if (qos == 1)
                {
                    SendPubAck(packetId);
                }

                _incomingQueue.Enqueue(new MqttIncomingMessage
                {
                    Topic = topic,
                    Payload = payload,
                    Qos = qos,
                    Retain = retain
                });
            }
            // Paket lainnya (4 = PUBACK, 9 = SUBACK, 13 = PINGRESP) tidak memerlukan aksi tambahan
        }

        // =====================================================================
        // Pembangun Paket Wire-Format MQTT 3.1.1
        // =====================================================================

        private byte[] BuildConnectPacket()
        {
            using (var varHeaderAndPayload = new MemoryStream())
            {
                // Protocol Name "MQTT"
                WriteMqttUtf8String(varHeaderAndPayload, "MQTT");
                // Protocol Level = 4 (MQTT 3.1.1)
                varHeaderAndPayload.WriteByte(0x04);

                // Connect Flags
                bool hasWill = !string.IsNullOrEmpty(lwtTopic);
                bool hasUser = !string.IsNullOrEmpty(username);
                bool hasPass = hasUser && !string.IsNullOrEmpty(password);

                byte connectFlags = 0x02; // Clean Session = 1
                if (hasWill)
                {
                    connectFlags |= 0x04; // Will Flag = 1
                    connectFlags |= (byte)((lwtQos & 0x03) << 3);
                    if (lwtRetain) connectFlags |= 0x20;
                }
                if (hasUser) connectFlags |= 0x80;
                if (hasPass) connectFlags |= 0x40;

                varHeaderAndPayload.WriteByte(connectFlags);

                // Keep Alive (2 bytes big-endian)
                varHeaderAndPayload.WriteByte((byte)((keepAliveSeconds >> 8) & 0xFF));
                varHeaderAndPayload.WriteByte((byte)(keepAliveSeconds & 0xFF));

                // Payload: 1. ClientId
                string effectiveClientId = string.IsNullOrEmpty(clientId)
                    ? $"agv1-unity-{Guid.NewGuid().ToString("N").Substring(0, 6)}"
                    : clientId;
                WriteMqttUtf8String(varHeaderAndPayload, effectiveClientId);

                // Payload: 2. Will Topic & 3. Will Message
                if (hasWill)
                {
                    WriteMqttUtf8String(varHeaderAndPayload, lwtTopic);
                    WriteMqttUtf8String(varHeaderAndPayload, lwtOfflinePayload ?? "offline");
                }

                // Payload: 4. Username & 5. Password
                if (hasUser)
                {
                    WriteMqttUtf8String(varHeaderAndPayload, username);
                }
                if (hasPass)
                {
                    WriteMqttUtf8String(varHeaderAndPayload, password);
                }

                return WrapFixedHeader(0x10, varHeaderAndPayload.ToArray());
            }
        }

        private bool SendPublishPacketInternal(string topic, string payload, byte qos, bool retain)
        {
            try
            {
                byte clampedQos = (byte)Mathf.Clamp(qos, 0, 1);
                byte fixedHeaderByte = (byte)(0x30 | (clampedQos << 1) | (retain ? 0x01 : 0x00));

                using (var ms = new MemoryStream())
                {
                    WriteMqttUtf8String(ms, topic);
                    if (clampedQos > 0)
                    {
                        ushort pid = GetNextPacketId();
                        ms.WriteByte((byte)((pid >> 8) & 0xFF));
                        ms.WriteByte((byte)(pid & 0xFF));
                    }

                    if (!string.IsNullOrEmpty(payload))
                    {
                        byte[] payloadBytes = Encoding.UTF8.GetBytes(payload);
                        ms.Write(payloadBytes, 0, payloadBytes.Length);
                    }

                    byte[] packet = WrapFixedHeader(fixedHeaderByte, ms.ToArray());
                    lock (_writeLock)
                    {
                        if (_networkStream == null) return false;
                        _networkStream.Write(packet, 0, packet.Length);
                        _networkStream.Flush();
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private void SendSubscribePacket(List<KeyValuePair<string, byte>> topics)
        {
            if (topics == null || topics.Count == 0) return;

            try
            {
                using (var ms = new MemoryStream())
                {
                    ushort pid = GetNextPacketId();
                    ms.WriteByte((byte)((pid >> 8) & 0xFF));
                    ms.WriteByte((byte)(pid & 0xFF));

                    foreach (var kv in topics)
                    {
                        WriteMqttUtf8String(ms, kv.Key);
                        ms.WriteByte((byte)(kv.Value & 0x01));
                    }

                    byte[] packet = WrapFixedHeader(0x82, ms.ToArray());
                    lock (_writeLock)
                    {
                        if (_networkStream == null) return;
                        _networkStream.Write(packet, 0, packet.Length);
                        _networkStream.Flush();
                    }
                }
            }
            catch
            {
                // Akan dicoba ulang saat reconnect
            }
        }

        private void SendPubAck(ushort packetId)
        {
            try
            {
                byte[] pubAck =
                {
                    0x40,
                    0x02,
                    (byte)((packetId >> 8) & 0xFF),
                    (byte)(packetId & 0xFF)
                };
                lock (_writeLock)
                {
                    _networkStream?.Write(pubAck, 0, pubAck.Length);
                }
            }
            catch
            {
                // Abaikan
            }
        }

        private void SendPingReq()
        {
            byte[] pingReq = { 0xC0, 0x00 };
            lock (_writeLock)
            {
                _networkStream?.Write(pingReq, 0, pingReq.Length);
                _networkStream?.Flush();
            }
        }

        private ushort GetNextPacketId()
        {
            lock (_writeLock)
            {
                ushort id = _nextPacketId++;
                if (_nextPacketId == 0) _nextPacketId = 1;
                return id;
            }
        }

        private static void WriteMqttUtf8String(Stream stream, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
            int len = bytes.Length;
            stream.WriteByte((byte)((len >> 8) & 0xFF));
            stream.WriteByte((byte)(len & 0xFF));
            if (len > 0)
            {
                stream.Write(bytes, 0, len);
            }
        }

        private static byte[] WrapFixedHeader(byte fixedHeaderByte, byte[] body)
        {
            using (var ms = new MemoryStream())
            {
                ms.WriteByte(fixedHeaderByte);
                int remLen = body != null ? body.Length : 0;
                do
                {
                    byte encodedByte = (byte)(remLen % 128);
                    remLen /= 128;
                    if (remLen > 0)
                    {
                        encodedByte |= 0x80;
                    }
                    ms.WriteByte(encodedByte);
                } while (remLen > 0);

                if (body != null && body.Length > 0)
                {
                    ms.Write(body, 0, body.Length);
                }
                return ms.ToArray();
            }
        }

        private static int ReadRemainingLength(NetworkStream stream)
        {
            int multiplier = 1;
            int value = 0;
            byte encodedByte;
            do
            {
                int read = stream.ReadByte();
                if (read < 0) throw new EndOfStreamException("Unexpected EOF while reading MQTT remaining length.");
                encodedByte = (byte)read;
                value += (encodedByte & 127) * multiplier;
                multiplier *= 128;
                if (multiplier > 128 * 128 * 128)
                {
                    throw new InvalidDataException("Malformed MQTT remaining length.");
                }
            } while ((encodedByte & 128) != 0);

            return value;
        }

        private static byte[] ReadExactBytes(NetworkStream stream, int count)
        {
            byte[] buffer = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0)
                {
                    throw new EndOfStreamException("Unexpected EOF while reading MQTT packet body.");
                }
                offset += read;
            }
            return buffer;
        }

        private void CloseSocketSafe()
        {
            try
            {
                _networkStream?.Close();
            }
            catch { }
            _networkStream = null;

            try
            {
                _tcpClient?.Close();
            }
            catch { }
            _tcpClient = null;
        }
    }
}
