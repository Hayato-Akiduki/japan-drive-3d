using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using JapanDrive.Multiplayer;

namespace JapanDrive;

internal static class DirectRoom
{
    public const int Port = 5081;
    private const int MaxFrame = 16384;
    private const string Scheme = "japandrive";

    private sealed record Request(string? Code, string Action, Guid Token = default, PlayerPose? Pose = null);
    private sealed record Response(int Status, RoomTicket? Ticket = null, RoomSnapshot? Snapshot = null);

    public static bool TryInvite(string text, out Uri invite)
    {
        invite = null!;
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Scheme ||
            uri.HostNameType != UriHostNameType.IPv4 || !IsTailAddress(IPAddress.Parse(uri.Host)) ||
            uri.Port != Port || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.UserInfo.Length != 0 || !RoomProtocol.IsCode(uri.AbsolutePath.TrimStart('/').ToUpperInvariant()) ||
            uri.AbsolutePath.Length != RoomProtocol.CodeLength + 1) return false;
        invite = uri;
        return true;
    }

    public static Task<IRoomConnection> HostAsync(RoomMode mode) => Task.Run<IRoomConnection>(() =>
    {
        var tunnel = RequireTunnel();
        string code = RandomNumberGenerator.GetString(RoomProtocol.Alphabet, RoomProtocol.CodeLength);
        return new Host(code, mode, tunnel.Address);
    });

    private static bool IsTailAddress(IPAddress address) =>
        address.GetAddressBytes() is [100, >= 64 and <= 127, _, _];

    internal static string SelectTailscaleAddress(
        IEnumerable<(string Name, string Description, OperationalStatus Status, IPAddress[] Addresses)> adapters)
    {
        foreach (var adapter in adapters)
        {
            if (adapter.Status != OperationalStatus.Up ||
                !(adapter.Description.StartsWith("Tailscale", StringComparison.OrdinalIgnoreCase) ||
                  adapter.Name.StartsWith("Tailscale", StringComparison.OrdinalIgnoreCase))) continue;

            foreach (var address in adapter.Addresses)
            {
                if (IsTailAddress(address)) return address.ToString();
            }
        }
        return "";
    }

    private sealed record Tunnel(IPAddress Address, int Index);

    private static Tunnel RequireTunnel()
    {
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up) continue;
            var properties = adapter.GetIPProperties();
            var addresses = properties.UnicastAddresses.Select(a => a.Address).ToArray();
            var address = SelectTailscaleAddress([(adapter.Name, adapter.Description, adapter.OperationalStatus, addresses)]);
            if (address.Length != 0)
                return new Tunnel(IPAddress.Parse(address), properties.GetIPv4Properties().Index);
        }
        throw new HttpRequestException("Tailscale にログインして接続してから、もう一度お試しください。");
    }

    public static async Task<IRoomConnection> JoinAsync(string input)
    {
        if (!TryInvite(input, out var invite)) throw new InvalidDataException();
        var tunnel = RequireTunnel();
        string code = invite.AbsolutePath[1..].ToUpperInvariant();
        var host = IPAddress.Parse(invite.Host);
        var response = await SendAsync(tunnel, host, new Request(code, "join"));
        var ticket = response.Ticket;
        if (ticket == null || ticket.Code != code || ticket.Token == Guid.Empty ||
            ticket.Seat is < 2 or > RoomProtocol.Capacity || !Enum.IsDefined(ticket.Mode))
            throw new InvalidDataException();
        return new Guest(tunnel, host, ticket);
    }

    private static async Task<Response> SendAsync(Tunnel tunnel, IPAddress host, Request request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        using var tcp = new TcpClient(new IPEndPoint(tunnel.Address, 0)) { NoDelay = true };
        // Windows IP_UNICAST_IF takes the IPv4 interface index in network byte order.
        const SocketOptionName ipUnicastIf = (SocketOptionName)31;
        tcp.Client.SetSocketOption(SocketOptionLevel.IP, ipUnicastIf,
            IPAddress.HostToNetworkOrder(tunnel.Index));
        await tcp.ConnectAsync(host, Port, timeout.Token);
        using var stream = tcp.GetStream();
        await WriteAsync(stream, request, timeout.Token);
        var response = await ReadAsync<Response>(stream, timeout.Token);
        if (response.Status == 200) return response;
        string message = response.Status switch
        {
            404 => "ルームが見つかりません。最新の招待リンクを確認してください。",
            409 => "ルームが満員です（最大4人）。",
            423 => "試合中です。終了後に参加してください。",
            401 => "ホストとの接続が切れました。",
            _ => "ホストからエラーが返りました。",
        };
        throw new HttpRequestException(message, null, (HttpStatusCode)response.Status);
    }

    private static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(value);
        byte[] packet = new byte[4 + json.Length];
        BinaryPrimitives.WriteInt32BigEndian(packet, json.Length);
        json.CopyTo(packet, 4);
        await stream.WriteAsync(packet, token);
    }

    private static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length is <= 0 or > MaxFrame) throw new InvalidDataException();
        byte[] buffer = new byte[length];
        await stream.ReadExactlyAsync(buffer, token);
        return JsonSerializer.Deserialize<T>(buffer) ?? throw new InvalidDataException();
    }

    private sealed class Guest(Tunnel tunnel, IPAddress host, RoomTicket ticket) : IRoomConnection
    {
        public RoomTicket Ticket { get; } = ticket;
        public string? Invite => null;

        public async Task<RoomSnapshot> ExchangeAsync(PlayerPose pose)
        {
            var response = await SendAsync(tunnel, host, new Request(Ticket.Code, "pose", Ticket.Token, pose));
            if (response.Snapshot == null || !RoomProtocol.ValidSnapshot(response.Snapshot))
                throw new InvalidDataException();
            return response.Snapshot;
        }

        public async Task LeaveAsync()
        {
            try { await SendAsync(tunnel, host, new Request(Ticket.Code, "leave", Ticket.Token)); }
            catch (Exception e) when (e is SocketException or IOException or InvalidDataException or
                OperationCanceledException or HttpRequestException or JsonException) { }
        }
    }

    private sealed class Host : IRoomConnection
    {
        private sealed class Member(RoomTicket ticket)
        {
            public RoomTicket Ticket { get; } = ticket;
            public long LastSeen { get; set; } = Environment.TickCount64;
            public PlayerPose? Pose { get; set; }
        }

        private readonly object gate = new();
        private readonly List<Member> members;
        private readonly RoomMatch match;
        private readonly TcpListener listener;
        private readonly CancellationTokenSource close = new();
        private readonly SemaphoreSlim clientSlots = new(12);
        private readonly Task acceptLoop;
        public RoomTicket Ticket { get; }
        public string Invite { get; }

        public Host(string code, RoomMode mode, IPAddress bindAddress)
        {
            Ticket = new RoomTicket(code, Guid.NewGuid(), 1, mode);
            match = new RoomMatch(mode);
            Invite = $"{Scheme}://{bindAddress}:{Port}/{code}";
            members = [new Member(Ticket)];
            listener = new TcpListener(bindAddress, Port);
            listener.Start(20);
            acceptLoop = AcceptAsync(close.Token);
        }

        public Task<RoomSnapshot> ExchangeAsync(PlayerPose pose)
        {
            var snapshot = Handle(new Request(Ticket.Code, "pose", Ticket.Token, pose)).Snapshot;
            return snapshot == null ? Task.FromException<RoomSnapshot>(new InvalidDataException()) : Task.FromResult(snapshot);
        }

        public async Task LeaveAsync()
        {
            close.Cancel();
            listener.Stop();
            await acceptLoop;
            close.Dispose();
        }

        private async Task AcceptAsync(CancellationToken token)
        {
            try
            {
                while (true)
                {
                    await clientSlots.WaitAsync(token);
                    var client = await listener.AcceptTcpClientAsync(token);
                    _ = ServeAsync(client, token);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
        }

        private async Task ServeAsync(TcpClient client, CancellationToken token)
        {
            try
            {
                using (client)
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    if (client.Client.RemoteEndPoint is not IPEndPoint peer || !IsTailAddress(peer.Address)) return;
                    timeout.CancelAfter(TimeSpan.FromSeconds(2));
                    client.NoDelay = true;
                    using var stream = client.GetStream();
                    var request = await ReadAsync<Request>(stream, timeout.Token);
                    var response = request.Token == Ticket.Token ? new Response(401) : Handle(request);
                    await WriteAsync(stream, response, timeout.Token);
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or SocketException or JsonException or OperationCanceledException) { }
            finally { clientSlots.Release(); }
        }

        private Response Handle(Request request)
        {
            if (request.Code != Ticket.Code) return new Response(404);
            lock (gate)
            {
                members.RemoveAll(member => member.Ticket.Seat != 1 && Environment.TickCount64 - member.LastSeen > 30_000);
                if (request.Action == "join")
                {
                    if (match.Locked) return new Response(423);
                    if (members.Count >= RoomProtocol.Capacity) return new Response(409);
                    int seat = Enumerable.Range(2, RoomProtocol.Capacity - 1).First(n => members.All(m => m.Ticket.Seat != n));
                    var guest = new RoomTicket(Ticket.Code, Guid.NewGuid(), seat, match.Mode);
                    members.Add(new Member(guest));
                    return new Response(200, Ticket: guest);
                }
                var member = members.Find(m => m.Ticket.Token == request.Token);
                if (member == null) return new Response(401);
                if (request.Action == "leave")
                {
                    members.Remove(member);
                    return new Response(200);
                }
                if (request.Action != "pose" || request.Pose is not { } pose || !RoomProtocol.ValidPose(pose))
                    return new Response(400);
                member.LastSeen = Environment.TickCount64;
                member.Pose = pose;
                var players = members.Select(m => new RoomPlayer(m.Ticket.Seat, m.Pose)).ToArray();
                return new Response(200, Snapshot: match.Update(players, member.Ticket.Seat, pose, Environment.TickCount64));
            }
        }
    }
}
