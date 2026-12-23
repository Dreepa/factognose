import { DurableObject } from "cloudflare:workers";

// Only a derived routing ID crosses the HTTPS boundary. No database or logs.
export default {
  fetch(req, env) {
    const url = new URL(req.url);
    const room = req.headers.get("X-Factognose");
    if (req.method !== "GET" || url.pathname !== "/v1" || url.search ||
        req.headers.get("Upgrade")?.toLowerCase() !== "websocket" ||
        !/^[a-f0-9]{64}$/.test(room ?? "") || req.headers.has("Origin"))
      return new Response(null, {status:404});
    return env.ROOM.getByName(room).fetch(req);
  }
};

export class Pair extends DurableObject {
  fetch(req) {
    const role = req.headers.get("X-Role");
    if (!["master","guest"].includes(role)) return new Response(null,{status:400});
    if (this.ctx.getWebSockets(role).some(ws => ws.readyState === 1))
      return new Response(null,{status:409});
    const [client, server] = Object.values(new WebSocketPair());
    this.ctx.acceptWebSocket(server,[role]);
    server.serializeAttachment({role, start:Date.now(), last:0});
    return new Response(null,{status:101, webSocket:client});
  }
  webSocketMessage(ws, message) {
    const state = ws.deserializeAttachment();
    const now = Date.now();
    if (!(message instanceof ArrayBuffer) || message.byteLength > 4096 ||
        message.byteLength < 64 || now - state.start > 8*3600000 || now - state.last < 100) {
      ws.close(1008,"limits");
      return;
    }
    state.last = now;
    ws.serializeAttachment(state);
    for(const peer of this.ctx.getWebSockets(state.role === "guest" ? "master" : "guest"))
      if(peer.readyState === 1) peer.send(message);
  }
  webSocketClose(ws) { if(ws.readyState < 2) ws.close(1000); }
  webSocketError(ws) { ws.close(1011); }
}
