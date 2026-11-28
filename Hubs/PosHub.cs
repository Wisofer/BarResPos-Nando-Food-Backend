using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace BarRestPOS.Hubs;

[Authorize]
public class PosHub : Hub
{
}
