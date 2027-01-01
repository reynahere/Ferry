using System;
using System.Net;
using System.Net.Sockets;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Globalization;
using System.Web.Script.Serialization;

namespace Ferry
{
    internal static class Assets
    {
        internal static Stream Stream(string file) =>
            typeof(Assets).Assembly.GetManifestResourceStream(file) ?? throw new FileNotFoundException(file);
        internal static string Read(string file)
        {
            using (var reader = new StreamReader(Stream(file), Encoding.UTF8)) return reader.ReadToEnd();
        }
        internal static string Size(long length)
        {
            string[] units={"B","KB","MB","GB","TB","PB"};
            int i=0;
            double val=length;
            while (val>=1024 && i<units.Length-1) { i++; val/=1024; }
            return val.ToString("0.#", CultureInfo.CurrentCulture)+" "+units[i];
        }
    }

    internal sealed class Pick
    {
        public readonly string Path, Name;
        public readonly long Length;
        public Pick(string file) {
            var f = new FileInfo(file);
            if (!f.Exists || (f.Attributes & FileAttributes.Directory)!=0)
                throw new IOException("Choose individual files. To send a folder, zip it first.");
            if ((f.Attributes & (FileAttributes.Offline | (FileAttributes)0x400000 | (FileAttributes)0x40000))!=0)
                throw new IOException(f.Name+" isn't stored locally. Choose a file that is available offline.");
            Path=f.FullName;
            Name=f.Name;
            Length=f.Length;
        }
        public string Extension {
            get {
                string ext = System.IO.Path.GetExtension(Name).TrimStart('.').ToUpperInvariant();
                return ext.Length > 0 && ext.Length <= 5 ? ext : "FILE";
            }
        }
    }

    // Only these open, read-only handles can be downloaded. Requests never map to filesystem paths.
    internal sealed class SharedFile : IDisposable
    {
        internal readonly FileStream Data;
        internal readonly Pick Info;
        internal readonly string ZipName;
        internal int Id;
        internal SharedFile(Pick info, HashSet<string> seen)
        {
            Info=info;
            string name=info.Name;
            int n=2;
            while(!seen.Add(name)) name=Path.GetFileNameWithoutExtension(info.Name)+" ("+(n++)+")"+Path.GetExtension(info.Name);
            ZipName=name;
            Data=new FileStream(info.Path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
            if(Data.Length!=info.Length) {
                Data.Dispose();
                throw new IOException(info.Name+" changed size. Remove it and add it again.");
            }
        }
        public void Dispose() { lock(Data) Data.Dispose(); }
    }

    // The framework ZIP writer needs a running byte offset even for a non-seekable socket.
    internal sealed class ArchiveStream : Stream
    {
        readonly Stream socket;
        long offset;
        readonly bool chunked;
        static readonly byte[] CRLF={13,10};
        internal long Skip;
        public ArchiveStream(Stream output, bool chunks=false, long skip=0) { socket=output; chunked=chunks; Skip=skip; }
        void WriteLine(string text) {
            var bytes=Encoding.ASCII.GetBytes(text);
            socket.Write(bytes,0,bytes.Length);
            socket.Write(CRLF,0,2);
        }
        // The final zero chunk identifies a complete ZIP. A lost connection
        // or a cancellation must not be interpreted as a successful archive.
        internal void Complete() { if(chunked) {WriteLine("0"); WriteLine("");} }
        public override bool CanSeek => false;
        public override bool CanRead => false;
        public override bool CanWrite => true;
        public override long Length => offset;
        public override long Position { get=>offset; set=>throw new NotSupportedException(); }
        public override void Flush() => socket.Flush();
        public override void Write(byte[] buffer,int start,int count) {
            if(Skip>0) {
                int n=(int)Math.Min(Skip,count);
                Skip-=n; start+=n; count-=n;
            }
            if(count==0) return;
            if(chunked) WriteLine(count.ToString("X",CultureInfo.InvariantCulture));
            socket.Write(buffer,start,count);
            if(chunked) socket.Write(CRLF,0,2);
            offset+=count;
        }
        public override int Read(byte[] b,int i,int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin mode) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    internal sealed class PeerInfo {
        internal string Address, Device;
        internal DateTime Last;
        internal int Active, Paused;
        internal long Rate;
        internal bool Online => Active>0 || (DateTime.UtcNow-Last).TotalSeconds<12;
    }
    internal sealed class Transfer : IDisposable
    {
        readonly List<SharedFile> files = new List<SharedFile>();
        readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
        readonly TcpListener listener;
        readonly object gate=new object();
        readonly List<Download> jobs=new List<Download>();
        readonly HashSet<string> revoked=new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,PeerInfo> peers=new Dictionary<string,PeerInfo>();
        readonly DateTimeOffset archiveStamp=DateTimeOffset.Now;
        readonly byte[] recovery=Encoding.UTF8.GetBytes(Assets.Read("resume.js"));
        void Seen(string ip,string agent) {
            lock(gate) {
                if(!peers.TryGetValue(ip,out var p)) {
                    if(peers.Count>=128) peers.Remove(peers.Values.OrderBy(x=>x.Last).First().Address);
                    peers[ip]=p=new PeerInfo {Address=ip};
                }
                p.Device=agent.Contains("Android")?"Android":agent.Contains("iPhone")?"iPhone":agent.Contains("iPad")?"iPad":agent.Contains("Windows")?"Windows":agent.Contains("Macintosh")?"Apple device":"Browser";
                p.Last=DateTime.UtcNow;
            }
        }
        internal PeerInfo[] Devices() {
            lock(gate) {
                return peers.Values.Select(p=>{
                    var active=jobs.Where(j=>j.Live && j.Address==p.Address).Select(j=>j.Read(false)).ToList();
                    return new PeerInfo{Address=p.Address,Device=p.Device,Last=p.Last,Active=active.Count,
                        Paused=active.Count(j=>j.state=="Paused"),Rate=active.Sum(j=>j.rate)};
                }).OrderByDescending(x=>x.Online).ThenBy(x=>x.Address).ToArray();
            }
        }
        internal void ManageDevice(string ip,string op) {
            lock(gate) foreach(var j in jobs.Where(j=>j.Address==ip && j.Live).ToArray()) Change(j.Id,op);
        }
        readonly byte[] js=Encoding.UTF8.GetBytes(Assets.Read("phone.js"));
        readonly string template=Assets.Read("phone.html");
        byte[] index;
        string fragment, summary;
        int nextId, revision;
        internal volatile bool SharedControls;
        internal ProgressInfo[] Progress() {
            lock(gate) return jobs.OrderByDescending(j=>j.Live).Select(j=>j.Read(true)).ToArray();
        }
        internal bool Change(string id,string op,string remote=null) {
            lock(gate) {
                var job=jobs.FirstOrDefault(j=>j.Id==id);
                if(job==null || (remote!=null && !SharedControls && remote!=job.Address)) return false;
                if(op=="retry")return job.RequestRetry();
                bool result=job.Change(op);
                if(result && op=="cancel" && job.Ticket!=null) revoked.Add(job.Ticket);
                if(result) Touch();
                return result;
            }
        }
        internal void AddFiles(IEnumerable<Pick> additions)
        {
            lock(gate) {
                if(closed) throw new ObjectDisposedException("Ferry");
                var next=new List<SharedFile>();
                var names=new HashSet<string>(seen,StringComparer.OrdinalIgnoreCase);
                try {
                    foreach(var f in additions) {
                        if(files.Any(x=>String.Equals(x.Info.Path,f.Path,StringComparison.OrdinalIgnoreCase))) continue;
                        next.Add(new SharedFile(f,names){ Id=nextId++ });
                    }
                } catch { foreach(var f in next) f.Dispose(); throw; }
                if(next.Count==0)return;
                seen.UnionWith(names);
                files.AddRange(next);
                RefreshIndex();
                Touch();
            }
        }
        internal bool Remove(Pick pick,bool cancel)
        {
            lock(gate) {
                var file=files.FirstOrDefault(x=>x.Info==pick);
                if(file==null) return true;
                var affected=jobs.Where(j=>j.Live && j.Parts.Contains(file)).ToArray();
                if(affected.Length>0 && !cancel) return false;
                foreach(var j in affected) Change(j.Id,"cancel");
                files.Remove(file); seen.Remove(file.ZipName);
                file.Dispose(); RefreshIndex(); Touch();
                return true;
            }
        }
        readonly string prefix;
        internal readonly Link Network;
        internal readonly string Url;
        volatile bool closed;
        long activity=DateTime.UtcNow.Ticks, bytesSent;
        int active, opened, completed;
        internal int Active => Volatile.Read(ref active);
        internal int Completed => Volatile.Read(ref completed);
        internal bool Opened => Volatile.Read(ref opened)>0;
        internal long Bytes => Interlocked.Read(ref bytesSent);
        internal TimeSpan Idle => TimeSpan.FromTicks(DateTime.UtcNow.Ticks-Interlocked.Read(ref activity));
        void Touch() => Interlocked.Exchange(ref activity, DateTime.UtcNow.Ticks);
        internal bool Healthy => !closed && !(serving?.IsCompleted ?? true);
        readonly Task serving;

        internal Transfer(Link link, IList<Pick> selection)
        {
            if (selection.Count==0) throw new ArgumentException("Choose at least one file.");
            Network=link;
            try {
                AddFiles(selection);
                prefix="/"+RandomText.Token()+"/";
                listener=new TcpListener(link.IP,0);
                listener.ExclusiveAddressUse=true;
                listener.Start(16);
                Url="http://"+listener.LocalEndpoint+prefix;
                serving=Loop();
            } catch { Dispose(); throw; }
        }

        bool AllowZip => files.Count>1 && files.Count<65000 && files.All(f=>f.Info.Length<4000000000L);

        void RefreshIndex()
        {
            string count=files.Count+" file"+(files.Count==1?"":"s");
            var items = new StringBuilder();
            for (int i=0;i<files.Count;i++) {
                var f=files[i].Info;
                string name=WebUtility.HtmlEncode(f.Name);
                items.Append("<a class='row' href='./f/"+files[i].Id+"' download=\""+name+"\"><span class='tile'>"+
                    WebUtility.HtmlEncode(f.Extension)+"</span><span class='file'><bdi>"+name+"</bdi><small>"+
                    Assets.Size(f.Length)+"</small></span><svg aria-hidden='true'><use href='#save'/></svg></a>");
            }

            summary=count+"   ·   "+Assets.Size(files.Sum(f=>f.Info.Length));
            fragment=items.ToString();
            revision++;
            index=Encoding.UTF8.GetBytes(template.Replace("{{summary}}",summary).Replace("{{revision}}",revision.ToString())
                .Replace("{{hidden}}",AllowZip?"":"hidden").Replace("{{files}}",fragment));
        }
        byte[] State(string requested,string remote)
        {
            lock(gate) {
                bool shared=SharedControls;
                var items=jobs.Where(j=>j.Address==remote || (shared && j.Live))
                    .OrderByDescending(j=>j.Live).Take(16).Select(j=>j.Read(false)).ToArray();
                var json=new JavaScriptSerializer {MaxJsonLength=int.MaxValue};
                return Encoding.UTF8.GetBytes(json.Serialize(new {
                    revision, summary, list=requested==revision.ToString()?null:fragment,
                    zip=AllowZip, shared, jobs=items, count=files.Count
                }));
            }
        }

        async Task Loop()
        {
            while (!closed) {
                TcpClient c;
                try { c=await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { if(closed) return; await Task.Delay(150).ConfigureAwait(false); continue; }
                try {
                    var remote=((IPEndPoint)c.Client.RemoteEndPoint).Address;
                    lock(clients) {
                        if (closed || !Network.Local(remote) || clients.Count>=32) { c.Close(); continue; }
                        clients.Add(c);
                    }
                    _ = Task.Run(()=>Handle(c));
                } catch { c.Close(); }
            }
        }
        void Handle(TcpClient client)
        {
            try {
                client.ReceiveTimeout=5000;
                client.SendTimeout=30000;
                client.NoDelay=true;
                client.SendBufferSize=524288;
                using (NetworkStream s=client.GetStream()) {
                    byte[] header = new byte[16384];
                    int n=0;
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    while(n<header.Length && clock.ElapsedMilliseconds<6000) {
                        int got=s.Read(header,n,header.Length-n);
                        if (got==0) return;
                        n+=got;
                        if (n>=4 && header[n-4]==13 && header[n-3]==10 && header[n-2]==13 && header[n-1]==10) {
                            Serve(client,s,Encoding.ASCII.GetString(header,0,n)); return;
                        }
                    }
                    Reply(s,"400 Bad Request",0);
                }
            } catch (IOException) { } catch (InvalidDataException) { } catch (SocketException) { } catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { } catch (ArgumentException) { }
            finally { lock(clients) clients.Remove(client); client.Close(); }
        }
        static void Reply(Stream s, string status, long? length, string extra="")
        {
            string response="HTTP/1.1 "+status+"\r\nConnection: close\r\nCache-Control: no-store, private\r\n"+
                "Referrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\n"+
                "Content-Security-Policy: default-src 'none'; connect-src 'self'; script-src 'self'; style-src 'unsafe-inline'; img-src data:; base-uri 'none'; frame-ancestors 'none'; form-action 'none'\r\n"+
                (length.HasValue ? "Content-Length: "+length.Value+"\r\n" : "") + extra + "\r\n";
            var b=Encoding.ASCII.GetBytes(response);
            s.Write(b,0,b.Length);
        }
        static string Attachment(string name) {
            return "Content-Disposition: attachment; filename*=UTF-8''"+Uri.EscapeDataString(name)+"\r\n";
        }
        static bool ParseRange(string range, long length, out long start, out long last)
        {
            start=0; last=length-1;
            if (range==null) return true;
            if (length==0 || !range.StartsWith("bytes=",StringComparison.OrdinalIgnoreCase)) return false;
            var p=range.Substring(6).Split('-');
            if(p.Length!=2) return false;
            if(p[0]=="") {
                if(!long.TryParse(p[1],NumberStyles.None,CultureInfo.InvariantCulture,out long count) || count==0) return false;
                start=Math.Max(0,length-count);
            } else {
                if(!long.TryParse(p[0],NumberStyles.None,CultureInfo.InvariantCulture,out start)) return false;
                if(p[1]!="") {
                    if(!long.TryParse(p[1],NumberStyles.None,CultureInfo.InvariantCulture,out long end)) return false;
                    last=Math.Min(end,last);
                }
            }
            return start<=last;
        }

        void Serve(TcpClient client, NetworkStream s,string request)
        {
            var lines=request.Split(new[]{"\r\n"},StringSplitOptions.None);
            var parts=lines[0].Split(' ');
            if(parts.Length!=3 || !(parts[2]=="HTTP/1.1" || parts[2]=="HTTP/1.0")) { Reply(s,"400 Bad Request",0);return; }
            bool head=parts[0]=="HEAD", post=parts[0]=="POST";
            string path=parts[1], range=null, agent="";
            if(!path.StartsWith(prefix,StringComparison.Ordinal)) { Reply(s,"404 Not Found",0);return; }
            bool control=false,recover=false;
            int zipVersion=0;
            long skip=0;
            for(int j=1;j<lines.Length;j++) {
                if(lines[j].StartsWith("Range:",StringComparison.OrdinalIgnoreCase)) range=lines[j].Substring(6).Trim();
                if(lines[j].StartsWith("User-Agent:",StringComparison.OrdinalIgnoreCase)) agent=lines[j];
                if(lines[j].Equals("X-Ferry: 1",StringComparison.OrdinalIgnoreCase)) control=true;
                if(lines[j].Equals("X-Ferry-Resume: 1",StringComparison.OrdinalIgnoreCase)) recover=true;
                if(lines[j].StartsWith("X-Ferry-Skip:",StringComparison.OrdinalIgnoreCase))
                    long.TryParse(lines[j].Split(':')[1].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out skip);
                if(lines[j].StartsWith("X-Ferry-Version:",StringComparison.OrdinalIgnoreCase))
                    int.TryParse(lines[j].Split(':')[1].Trim(),out zipVersion);
            }
            path=path.Substring(prefix.Length);
            string remote=((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString();
            if(post && path.StartsWith("control/",StringComparison.Ordinal)) {
                var fields=path.Split('/');
                if(!control || fields.Length!=3) { Reply(s,"403 Forbidden",0);return; }
                bool changed=Change(fields[1],fields[2],remote);
                Reply(s,changed?"204 No Content":"409 Conflict",0);
                return;
            }
            if(!head && parts[0]!="GET") { Reply(s,"405 Method Not Allowed",0,"Allow: GET, HEAD\r\n");return; }
            if(path=="" || path=="resume.js" || path=="phone.js" || path.StartsWith("state/",StringComparison.Ordinal)) {
                if(!head)Seen(remote,agent);
                byte[] data;
                string type;
                if (path=="") {
                    lock(gate) data=index;
                    if(!head) { Touch(); Interlocked.Increment(ref opened); }
                    type="text/html";
                } else if (path=="resume.js") {
                    data=recovery; type="application/javascript";
                } else if (path=="phone.js") {
                    data=js; type="application/javascript";
                } else {
                    data=State(path.Substring(6),remote);
                    type="application/json";
                }
                Reply(s,"200 OK",data.Length,"Content-Type: "+type+"; charset=utf-8\r\n");
                if(!head)s.Write(data,0,data.Length);
                return;
            }
            string ticket=null;
            int q=path.IndexOf("?d=",StringComparison.Ordinal);
            if(q>0) {
                ticket=path.Substring(q+3);
                if(ticket.Length!=32 || ticket.Any(c=>!Uri.IsHexDigit(c))) { Reply(s,"404 Not Found",0);return; }
                path=path.Substring(0,q);
            }

            SharedFile[] batch;
            bool zip=path=="bundle", useChunks=parts[2]=="HTTP/1.1";
            long first=0, last=0, count;
            Download job=null;
            string extra, status="200 OK";
            lock(gate) {
                if(closed || (ticket!=null && revoked.Contains(ticket))) { Reply(s,"410 Gone",0);return; }
                if (zip) {
                    if(skip>0 && (!recover || zipVersion!=revision)) {Reply(s,"409 Conflict",0);return;}
                    if(!AllowZip) {Reply(s,"404 Not Found",0);return;}
                    batch=files.ToArray(); count=batch.Sum(f=>f.Info.Length);
                    if(skip>count+count/16+65536L+batch.Length*4096L) {Reply(s,"416 Range Not Satisfiable",0);return;}
                    extra=(useChunks?"Transfer-Encoding: chunked\r\n":"")+"Content-Type: application/zip\r\nAccept-Ranges: none\r\n"+Attachment("Ferry.zip");
                } else {
                    if(!path.StartsWith("f/",StringComparison.Ordinal) ||
                        !int.TryParse(path.Substring(2),NumberStyles.None,CultureInfo.InvariantCulture,out int id) ||
                        path!="f/"+id) {Reply(s,"404 Not Found",0);return;}
                    var target=files.FirstOrDefault(f=>f.Id==id);
                    if(target==null) {Reply(s,"404 Not Found",0);return;}
                    batch=new[]{target};
                    long size=target.Info.Length;
                    if(!ParseRange(range,size,out first,out last)) {
                        Reply(s,"416 Range Not Satisfiable",0,"Content-Range: bytes */"+size+"\r\n");return;
                    }
                    count=last-first+1;
                    string partial=range==null?"":"Content-Range: bytes "+first+"-"+last+"/"+size+"\r\n";
                    if(range!=null)status="206 Partial Content";
                    extra="Content-Type: application/octet-stream\r\nAccept-Ranges: bytes\r\n"+partial+Attachment(target.Info.Name);
                }
                if(zip && recover) extra+="X-Ferry-Version: "+revision+"\r\nX-Ferry-Skip: "+skip+"\r\n";
                if(!head) {
                    Seen(remote,agent);
                    if(Active>=12) { Reply(s,"503 Service Unavailable",0,"Retry-After: 3\r\n");return; }
                    if(recover && ticket!=null) {
                        foreach(var old in jobs.Where(j=>j.Ticket==ticket && j.Address==remote).ToArray()){
                            if(old.Live)old.Change("cancel");
                            jobs.Remove(old);
                        }
                    }
                    job=new Download(client,agent,batch,count,zip?"Ferry.zip":batch[0].Info.Name,ticket,recover&&!zip?first:0);
                    job.Recoverable=recover && ticket!=null;
                    extra+="X-Ferry-Job: "+job.Id+"\r\n";
                    jobs.Insert(0,job);
                    while(jobs.Count>36) {
                        int old=jobs.FindLastIndex(j=>!j.Live);
                        if(old<0)break;
                        jobs.RemoveAt(old);
                    }
                    Interlocked.Increment(ref active);
                    Touch();
                }
            }
            bool ok=false;
            try {
                Reply(s,status,zip?(long?)null:count,extra);
                if(head) return;
                var buffer=new byte[262144];
                if(zip) {
                    var wire=new ArchiveStream(s,useChunks,skip);
                    using(var buffered=new BufferedStream(wire,262144))
                    using(var archive=new ZipArchive(new ArchiveStream(buffered),ZipArchiveMode.Create,true,Encoding.UTF8)) {
                        foreach (var f in batch) {
                            job.Check();
                            var entry=archive.CreateEntry(f.ZipName,AlreadyCompressed(f.Info.Extension)?CompressionLevel.NoCompression:CompressionLevel.Fastest);
                            entry.LastWriteTime=archiveStamp;
                            using (var output=entry.Open()) Copy(job,f,output,0,f.Info.Length,buffer);
                        }
                    }
                    if(wire.Skip>0)throw new IOException("Invalid ZIP offset");
                    wire.Complete();
                } else Copy(job,batch[0],s,first,count,buffer);
                s.Flush();
                ok=true;
            } finally {
                if(job!=null) {
                    job.Finish(ok);
                    if(ok) Interlocked.Increment(ref completed);
                    Touch(); Interlocked.Decrement(ref active);
                }
            }
        }

        static bool AlreadyCompressed(string extension) {
            switch(extension) {
                case "JPG": case "JPEG": case "PNG": case "HEIC": case "WEBP": case "MP4": case "MOV":
                case "MKV": case "M4V": case "MP3": case "AAC": case "M4A": case "ZIP": case "7Z":
                case "RAR": case "GZ": case "APK": case "WEBM": case "AVIF": return true;
                default: return false;
            }
        }
        void Copy(Download job, SharedFile file, Stream dest, long pos, long count, byte[] buffer)
        {
            while (count>0) {
                job.Check();
                int got;
                lock(file.Data) {
                    if(closed) throw new ObjectDisposedException("Sharing stopped");
                    if(file.Data.Position!=pos) file.Data.Position=pos;
                    got=file.Data.Read(buffer,0,(int)Math.Min(buffer.Length,count));
                }
                if(got<=0) throw new EndOfStreamException();
                dest.Write(buffer,0,got);
                pos+=got; count-=got;
                job.Add(got);
                Interlocked.Add(ref bytesSent,got);
                Touch();
            }
        }

        public void Dispose()
        {
            if(closed) return;
            closed=true;
            listener?.Stop();
            lock(gate) foreach(var j in jobs) if(j.Live) j.Change("cancel");
            lock(clients) foreach(var client in clients) client.Close();
            foreach(var f in files) f.Dispose();
        }
    }
}
