using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Text;
using C = ClientPackets;
using S = ServerPackets;

internal static class Program
{
    private static readonly ServerOptions Options = ServerOptions.Parse(Environment.GetCommandLineArgs().Skip(1).ToArray());

    private static async Task Main()
    {
        if (Environment.GetCommandLineArgs().Skip(1).Contains("--self-test"))
        {
            RunProtocolSelfTest();
            return;
        }

        Packet.IsServer = true;
        var listener = new TcpListener(IPAddress.Any, Options.Port);
        listener.Start();
        Log($"模拟服务端启动：0.0.0.0:{Options.Port}");
        Log($"测试地图：Index={Options.MapIndex}, File={Options.MapFile}, Title={Options.MapTitle}");
        Log($"出生坐标：({Options.StartX},{Options.StartY})。注意：地图文件名和坐标必须与客户端本地资源一致。");

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            listener.Stop();
        };

        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(); }
            catch (SocketException) { break; }
            catch (ObjectDisposedException) { break; }

            _ = Task.Run(() => HandleClientAsync(client));
        }

        Log("模拟服务端已停止。");
    }

    private static async Task HandleClientAsync(TcpClient client)
    {
        client.NoDelay = true;
        string remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
        Log($"客户端连接：{remote}");
        Stage stage = Stage.Connected;
        Point location = new(Options.StartX, Options.StartY);
        MirDirection direction = MirDirection.Down;
        byte[] pending = Array.Empty<byte>();

        try
        {
            using (client)
            using (NetworkStream stream = client.GetStream())
            {
                await SendAsync(stream, new S.Connected());

                byte[] readBuffer = new byte[8192];
                while (client.Connected)
                {
                    int count = await stream.ReadAsync(readBuffer);
                    if (count == 0) break;

                    byte[] combined = new byte[pending.Length + count];
                    Buffer.BlockCopy(pending, 0, combined, 0, pending.Length);
                    Buffer.BlockCopy(readBuffer, 0, combined, pending.Length, count);
                    pending = combined;

                    while (pending.Length >= 4)
                    {
                        Packet packet;
                        byte[] remainder;
                        try { packet = Packet.ReceivePacket(pending, out remainder); }
                        catch (Exception ex)
                        {
                            Log($"[{remote}] 数据包解析失败：{ex.Message}");
                            return;
                        }

                        if (packet == null)
                            break;

                        pending = remainder;
                        Log($"[{remote}] 收到包：ID={packet.Index}, Type={packet.GetType().Name}, Stage={stage}");

                        switch (packet)
                        {
                            case C.ClientVersion:
                                if (stage != Stage.Connected) break;
                                await SendAsync(stream, new S.ClientVersion { Result = 1 });
                                stage = Stage.Login;
                                Log($"[{remote}] 版本握手通过（模拟端接受客户端版本 Hash）。");
                                break;

                            case C.Login login:
                                if (stage != Stage.Login) break;
                                Log($"[{remote}] 登录请求：Account={login.AccountID}（测试模式不校验账号密码）。");
                                await SendAsync(stream, new S.LoginSuccess
                                {
                                    Characters = new List<SelectInfo>
                                    {
                                        new()
                                        {
                                            Index = Options.CharacterIndex,
                                            Name = Options.CharacterName,
                                            Level = Options.Level,
                                            Class = Options.Class,
                                            Gender = Options.Gender,
                                            LastAccess = DateTime.Now
                                        }
                                    }
                                });
                                stage = Stage.Select;
                                break;

                            case C.StartGame start:
                                if (stage != Stage.Select || start.CharacterIndex != Options.CharacterIndex) break;
                                stage = Stage.Game;
                                await SendAsync(stream, new S.StartGame { Result = 4, Resolution = 800 });
                                await SendAsync(stream, new S.MapInformation
                                {
                                    MapIndex = Options.MapIndex,
                                    FileName = Options.MapFile,
                                    Title = Options.MapTitle,
                                    MiniMap = Options.MiniMap,
                                    BigMap = Options.BigMap,
                                    Lights = LightSetting.Normal,
                                    MapDarkLight = 0,
                                    WeatherParticles = WeatherSetting.无效果
                                });
                                await SendAsync(stream, new S.UserInformation
                                {
                                    ObjectID = Options.ObjectId,
                                    RealId = Options.ObjectId,
                                    Name = Options.CharacterName,
                                    NameColour = Color.White,
                                    Class = Options.Class,
                                    Gender = Options.Gender,
                                    Level = Options.Level,
                                    Location = location,
                                    Direction = direction,
                                    Hair = Options.Hair,
                                    HP = Options.HP,
                                    MP = Options.MP,
                                    Experience = 0,
                                    MaxExperience = 100,
                                    HasHero = false,
                                    Inventory = new UserItem[46],
                                    Equipment = new UserItem[14],
                                    QuestInventory = new UserItem[40],
                                    Gold = 0,
                                    Credit = 0,
                                    HasExpandedStorage = false,
                                    ExpandedStorageExpiryTime = DateTime.MinValue,
                                    AllowObserve = false,
                                    Observer = false
                                });
                                await SendAsync(stream, new S.TimeOfDay { Lights = LightSetting.Normal });
                                Log($"[{remote}] 测试角色已进入游戏：{Options.CharacterName} @ {location}。");
                                break;

                            case C.Turn turn:
                                if (stage != Stage.Game) break;
                                direction = turn.Direction;
                                await SendAsync(stream, new S.UserLocation { Location = location, Direction = direction });
                                break;

                            case C.Walk walk:
                                if (stage != Stage.Game) break;
                                direction = walk.Direction;
                                location = Step(location, direction, 1);
                                await SendAsync(stream, new S.UserLocation { Location = location, Direction = direction });
                                Log($"[{remote}] WALK -> {location}");
                                break;

                            case C.Run run:
                                if (stage != Stage.Game) break;
                                direction = run.Direction;
                                location = Step(location, direction, 2);
                                await SendAsync(stream, new S.UserLocation { Location = location, Direction = direction });
                                Log($"[{remote}] RUN -> {location}");
                                break;

                            case C.KeepAlive keepAlive:
                                await SendAsync(stream, new S.KeepAlive { Time = keepAlive.Time });
                                break;

                            case C.LogOut:
                                stage = Stage.Select;
                                await SendAsync(stream, new S.LogOutSuccess
                                {
                                    Characters = new List<SelectInfo>
                                    {
                                        new()
                                        {
                                            Index = Options.CharacterIndex,
                                            Name = Options.CharacterName,
                                            Level = Options.Level,
                                            Class = Options.Class,
                                            Gender = Options.Gender,
                                            LastAccess = DateTime.Now
                                        }
                                    }
                                });
                                break;

                            case C.Disconnect:
                                return;
                        }
                    }
                }
            }
        }
        catch (IOException ex)
        {
            Log($"[{remote}] 连接结束：{ex.Message}");
        }
        catch (SocketException ex)
        {
            Log($"[{remote}] 网络结束：{ex.Message}");
        }
        catch (Exception ex)
        {
            Log($"[{remote}] 未处理异常：{ex}");
        }
        finally
        {
            Log($"客户端断开：{remote}");
        }
    }

    private static void RunProtocolSelfTest()
    {
        AssertRoundTrip(new C.ClientVersion { VersionHash = Array.Empty<byte>() }, true);
        AssertRoundTrip(new C.Login { AccountID = "test", Password = "test" }, true);
        AssertRoundTrip(new C.StartGame { CharacterIndex = 1 }, true);
        AssertRoundTrip(new C.Turn { Direction = MirDirection.Down }, true);
        AssertRoundTrip(new C.Walk { Direction = MirDirection.DownRight }, true);
        AssertRoundTrip(new C.Run { Direction = MirDirection.Right }, true);
        AssertRoundTrip(new C.KeepAlive { Time = 123456789 }, true);

        AssertRoundTrip(new S.Connected(), false);
        AssertRoundTrip(new S.ClientVersion { Result = 1 }, false);
        AssertRoundTrip(new S.LoginSuccess
        {
            Characters = new List<SelectInfo>
            {
                new()
                {
                    Index = 1,
                    Name = "测试战士",
                    Level = 1,
                    Class = MirClass.Warrior,
                    Gender = MirGender.Male,
                    LastAccess = DateTime.Now
                }
            }
        }, false);
        AssertRoundTrip(new S.StartGame { Result = 4, Resolution = 800 }, false);
        AssertRoundTrip(new S.MapInformation
        {
            MapIndex = Options.MapIndex,
            FileName = Options.MapFile,
            Title = Options.MapTitle,
            Lights = LightSetting.Normal,
            WeatherParticles = WeatherSetting.无效果
        }, false);
        AssertRoundTrip(new S.UserInformation
        {
            ObjectID = Options.ObjectId,
            RealId = Options.ObjectId,
            Name = Options.CharacterName,
            NameColour = Color.White,
            Class = Options.Class,
            Gender = Options.Gender,
            Level = Options.Level,
            Location = new Point(Options.StartX, Options.StartY),
            Direction = MirDirection.Down,
            HP = Options.HP,
            MP = Options.MP,
            MaxExperience = 100,
            Inventory = new UserItem[46],
            Equipment = new UserItem[14],
            QuestInventory = new UserItem[40],
            ExpandedStorageExpiryTime = DateTime.MinValue
        }, false);
        AssertRoundTrip(new S.UserLocation
        {
            Location = new Point(Options.StartX + 1, Options.StartY),
            Direction = MirDirection.Right
        }, false);
        AssertRoundTrip(new S.TimeOfDay { Lights = LightSetting.Normal }, false);

        Log("协议序列化自检通过：客户端请求包 7 种，服务端响应包 8 种。");
    }

    private static void AssertRoundTrip(Packet packet, bool parsingClientPacket)
    {
        Packet.IsServer = parsingClientPacket;
        byte[] bytes = packet.GetPacketBytes().ToArray();
        Packet parsed = Packet.ReceivePacket(bytes, out byte[] extra);
        if (parsed == null || parsed.GetType() != packet.GetType() || extra.Length != 0)
            throw new InvalidOperationException($"协议自检失败：{packet.GetType().Name}");

        Log($"协议自检 OK：ID={packet.Index}, Type={packet.GetType().Name}, Bytes={bytes.Length}");
    }

    private static Point Step(Point from, MirDirection direction, int distance)
    {
        int dx = 0, dy = 0;
        switch (direction)
        {
            case MirDirection.Up: dy = -1; break;
            case MirDirection.UpRight: dx = 1; dy = -1; break;
            case MirDirection.Right: dx = 1; break;
            case MirDirection.DownRight: dx = 1; dy = 1; break;
            case MirDirection.Down: dy = 1; break;
            case MirDirection.DownLeft: dx = -1; dy = 1; break;
            case MirDirection.Left: dx = -1; break;
            case MirDirection.UpLeft: dx = -1; dy = -1; break;
        }
        return new Point(from.X + dx * distance, from.Y + dy * distance);
    }

    private static async Task SendAsync(NetworkStream stream, Packet packet)
    {
        byte[] bytes = packet.GetPacketBytes().ToArray();
        await stream.WriteAsync(bytes);
        Log($"发送包：ID={packet.Index}, Type={packet.GetType().Name}, Bytes={bytes.Length}");
    }

    private static void Log(string message) =>
        Console.WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}");

    private enum Stage { Connected, Login, Select, Game }

    private sealed class ServerOptions
    {
        public int Port = 7000;
        public int CharacterIndex = 1;
        public uint ObjectId = 10001;
        public string CharacterName = "测试战士";
        public ushort Level = 1;
        public MirClass Class = MirClass.Warrior;
        public MirGender Gender = MirGender.Male;
        public byte Hair = 0;
        public int HP = 100;
        public int MP = 50;
        public int MapIndex = 0;
        public string MapFile = "0";
        public string MapTitle = "第一阶段测试地图";
        public ushort MiniMap = 0;
        public ushort BigMap = 0;
        public int StartX = 330;
        public int StartY = 270;

        public static ServerOptions Parse(string[] arguments)
        {
            var options = new ServerOptions();
            for (int i = 0; i + 1 < arguments.Length; i += 2)
            {
                string value = arguments[i + 1];
                switch (arguments[i])
                {
                    case "--port": options.Port = int.Parse(value); break;
                    case "--map-index": options.MapIndex = int.Parse(value); break;
                    case "--map-file": options.MapFile = value; break;
                    case "--map-title": options.MapTitle = value; break;
                    case "--x": options.StartX = int.Parse(value); break;
                    case "--y": options.StartY = int.Parse(value); break;
                    case "--character": options.CharacterName = value; break;
                    case "--character-index": options.CharacterIndex = int.Parse(value); break;
                }
            }
            return options;
        }
    }
}
