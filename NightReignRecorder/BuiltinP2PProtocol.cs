using NightReignRecorder.Core;
namespace NightReignRecorder;
internal sealed record BuiltinP2PRequest(int Version,string Nonce,string SessionKey,string[] Ids);
internal sealed record BuiltinP2PResponse(int Version,string Nonce,string SessionKey,PeerTelemetry[] Peers,string Status,
    bool Attached,bool EtwRunning,int LegacyPeers,long Samples,long Sends,long Receives);
