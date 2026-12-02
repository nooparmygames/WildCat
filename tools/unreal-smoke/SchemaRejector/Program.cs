using System.Net.WebSockets;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
app.UseWebSockets();
app.Map("/ws/v2", async context =>
{
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    await socket.ReceiveAsync(new ArraySegment<byte>(new byte[1024]), context.RequestAborted);
    await socket.CloseOutputAsync(WebSocketCloseStatus.ProtocolError, "Incompatible WildCat schema version.", context.RequestAborted);
});
await app.RunAsync();
