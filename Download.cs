using System;
using System.IO;
using System.Net.Sockets;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Ferry
{
    // A download has its own socket and an immutable list of input files.
    internal sealed class ProgressInfo
    {
        public string id, name, peer, state, speed, remaining, amount;
        public int percent;
        public bool canRetry;
        public string retry, ticket;
        public long rate, sent, size;
        public bool live => state=="Sending" || state=="Paused";
    }

    internal sealed class Download
    {
        internal readonly string Id=RandomText.Token();
        internal readonly string Address, Name, Peer, Ticket;
        internal readonly SharedFile[] Parts;
        internal readonly long Size;
        readonly TcpClient client;
        string retry;
        internal bool Recoverable;
        internal bool Interrupted {get {lock(gate) return state=="Interrupted";}}
        internal bool RequestRetry() {
            lock(gate) {
                if(!Recoverable || !Interrupted) return false;
                retry=RandomText.Token();
                return true;
            }
        }
        readonly Stopwatch watch=Stopwatch.StartNew();
        readonly object gate=new object();
        long done, sampled, sampledAt, pausedAt;
        double speed;
        string state="Sending";
        internal Download(TcpClient socket, string agent, SharedFile[] parts, long length, string name, string ticket, long offset=0)
        {
            client=socket;
            Parts=parts;
            Name=name;
            Ticket=ticket;
            Size=length+offset;
            sampled=done=offset;
            Address=((System.Net.IPEndPoint)socket.Client.RemoteEndPoint).Address.ToString();
            string kind=agent.Contains("Android")?"Android":agent.Contains("iPhone")?"iPhone":agent.Contains("iPad")?"iPad":
                agent.Contains("Windows")?"Windows":agent.Contains("Macintosh")?"Apple device":"Browser";
            Peer=kind+"  ·  "+Address;
        }
        internal bool Live { get { lock(gate) return state=="Sending" || state=="Paused"; } }
        internal bool Change(string op)
        {
            lock (gate) {
                if (!Live) return false;
                if (op=="pause" && state=="Sending") {
                    pausedAt=watch.ElapsedMilliseconds;
                    state="Paused"; speed=0; return true;
                }
                if (op=="resume" && state=="Paused") {
                    sampled=Interlocked.Read(ref done); sampledAt=watch.ElapsedMilliseconds;
                    state="Sending"; Monitor.PulseAll(gate); return true;
                }
                if (op!="cancel") return false;
                state="Canceled"; speed=0;
                Monitor.PulseAll(gate);
            }
            Abort();
            return true;
        }
        void Abort() {
            try { client.Client?.Close(0); } catch { }
        }
        internal void Check()
        {
            lock(gate) {
                while(state=="Paused") {
                    if (watch.ElapsedMilliseconds-pausedAt>=300000) {
                        state="Canceled"; Abort(); break;
                    }
                    var socket=client.Client;
                    if(socket==null || (socket.Poll(0,SelectMode.SelectRead) && socket.Available==0)) throw new IOException();
                    Monitor.Wait(gate,400);
                }
                if(state!="Sending") throw new IOException("Transfer ended.");
            }
        }
        internal void Add(int count) => Interlocked.Add(ref done,count);
        internal void Finish(bool ok) {
            lock(gate) {
                if(Live) state=ok?"Sent":"Interrupted";
                speed=0;
                Monitor.PulseAll(gate);
            }
        }
        internal ProgressInfo Read(bool includePeer)
        {
            lock(gate) {
                long n=Interlocked.Read(ref done), now=watch.ElapsedMilliseconds;
                long elapsed=now-sampledAt;
                if(state=="Sending" && elapsed>=400) {
                    double sample=1000.0*(n-sampled)/elapsed;
                    speed=speed==0 || elapsed>2500 ? sample : speed*.48+sample*.52;
                    if(sample==0 && speed<8192) speed=0;
                    sampled=n; sampledAt=now;
                }
                var rate=state=="Sending"?(long)speed:0;
                double seconds=rate>0?Math.Ceiling((double)(Size-n)/rate):0;
                string eta=seconds<1?"":seconds<60?seconds+"s left":seconds<3600?
                    Math.Floor(seconds/60)+"m "+(seconds%60)+"s left":Math.Floor(seconds/3600)+"h "+Math.Floor(seconds%3600/60)+"m left";
                return new ProgressInfo {
                    id=Id, name=Name, state=state, peer=includePeer?Peer:null, sent=n, size=Size,
                    canRetry=Recoverable && state=="Interrupted", retry=retry, ticket=Recoverable?Ticket:null,
                    rate=rate, speed=rate>0?Assets.Size(rate)+"/s":"", remaining=eta,
                    percent=state=="Sent"?100:Size==0?0:(int)Math.Min(99,100.0*n/Size),
                    amount=Assets.Size(n)+" of "+Assets.Size(Size)
                };
            }
        }
    }
}
