using System;
using System.Collections.Generic;
using System.Text;

namespace ZXMAK2.Hardware.TsConf
{
    internal sealed partial class Vdac4Esp
    {
        private bool coreApp;
        private byte coreState;

        private static bool ValidCore(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 15) return false;
            foreach (char c in name)
                if (!(c >= 'A' && c <= 'Z') && !(c >= '0' && c <= '9') &&
                    c != '_' && c != '-' && c != '.') return false;
            return true;
        }

        // Shared read-only FAT walker for CORES and direct player streams.
        // No mapping of FAT names to host paths, flash or executable code.
        private sealed class CoreCatalog
        {
            private readonly Vdac4Esp device;
            private readonly byte[] data;
            private long fat, root, first, limit, fatBytes;
            private int group, entry, rootBlocks;
            private uint rootCluster;
            private int budget = 512;
            private readonly List<string> names = new List<string>();
            private readonly List<uint> sizes = new List<uint>();
            private readonly HashSet<string> modules = new HashSet<string>();

            internal CoreCatalog(Vdac4Esp owner) { device=owner; data=owner.sector; }
            private int Word(int i) { return data[i] | data[i+1]<<8; }
            private uint Dword(int i) { return (uint)Word(i) | ((uint)Word(i+2)<<16); }
            private bool Read(long n)
            {
                return --budget >= 0 && n >= 0 && n < limit && device.ReadSector((uint)n);
            }

            private bool Volume()
            {
                long start=0;
                limit=device.capacity;
                if (!Read(0) || Word(510)!=0xaa55) return false;
                if (Word(11)!=Sector || (data[0]!=0xeb && data[0]!=0xe9))
                {
                    start=Dword(454);
                    long end=start+Dword(458);
                    if (start==0 || end>limit) return false;
                    limit=end;
                    if (!Read(start) || Word(510)!=0xaa55 || Word(11)!=Sector) return false;
                }
                group=data[13];
                int reserved=Word(14), copies=data[16];
                if (group==0 || (group&(group-1))!=0 || reserved==0 || copies<1 || copies>2) return false;
                long total=Word(19)!=0 ? (long)Word(19) : Dword(32);
                if (total==0 || start+total>limit) return false;
                limit=start+total;
                entry=Word(22)==0 ? 4 : 2;
                long span=entry==4 ? (long)Dword(36) : Word(22);
                fatBytes=span*Sector;
                fat=start+reserved;
                root=fat+copies*span;
                rootBlocks=(Word(17)+15)/16;
                first=root+rootBlocks;
                rootCluster=entry==4 ? Dword(44)&0x0fffffffu : 0;
                if (span==0 || first>=limit || (entry==4 ? rootBlocks!=0 || rootCluster<2 :
                    rootBlocks==0 || (limit-first)/group<4085)) return false;
                return true;
            }

            // Map clusters once. Keep memory bounded independently of claimed
            // file size. Bad chains and maps over budget use the plugin fallback.
            internal bool Map(uint cluster,uint length,CardStream stream)
            {
                if (length==0 || !Volume()) return false;
                long bytes=(long)group*Sector;
                long count=(length+bytes-1)/bytes;
                if (count>65536 || count>(limit-first)/group) return false;
                stream.Group=group;
                stream.Blocks=new uint[count];
                var seen=new HashSet<uint>();
                long cached=-1;
                budget=(int)count;
                for (int i=0;i<count;i++)
                {
                    long pos=first+((long)cluster-2)*group;
                    long at=(long)cluster*entry;
                    if (cluster<2 || cluster>=(entry==4 ? 0x0ffffff0u : 0xfff0u) ||
                        pos+group>limit || at+entry>fatBytes || !seen.Add(cluster)) return false;
                    stream.Blocks[i]=(uint)pos;
                    long block=fat+at/Sector;
                    if (cached!=block && !Read(block)) return false;
                    cached=block;
                    int j=(int)(at%Sector);
                    cluster=entry==4 ? Dword(j)&0x0fffffffu : (uint)Word(j);
                }
                return cluster>=(entry==4 ? 0x0ffffff8u : 0xfff8u);
            }

            internal bool Scan()
            {
                if (!Volume()) return false;
                uint folder;
                if (!Directory(rootCluster,true,out folder) || folder<2) return false;
                uint unused;
                return Directory(folder,false,out unused);
            }

            private static readonly int[] LfnOffsets={1,3,5,7,9,14,16,18,20,22,24,28,30};
            private bool Directory(uint cluster,bool findFolder,out uint folder)
            {
                folder=0;
                var visited=new HashSet<uint>();
                int want=-1, sum=0;
                var longName=new char[26];
                for (;;)
                {
                    long pos=cluster==0 ? root : first+((long)cluster-2)*group;
                    int blocks=cluster==0 ? rootBlocks : group;
                    if (cluster!=0 && (cluster<2 || !visited.Add(cluster) ||
                        ((long)cluster+1)*entry>fatBytes || pos+blocks>limit)) return false;
                    for (int j=0;j<blocks;j++)
                    {
                        if (!Read(pos+j)) return false;
                        for (int p=0;p<Sector;p+=32)
                        {
                            if (data[p]==0) return true;
                            if (data[p]==0xe5) { want=-1; continue; }
                            int flags=data[p+11];
                            if (flags==15)
                            {
                                int part=data[p]&63;
                                if ((data[p]&64)!=0)
                                {
                                    Array.Clear(longName,0,longName.Length);
                                    want=part;
                                    sum=data[p+13];
                                }
                                if (part!=want || part<1 || part>2 || data[p+13]!=sum)
                                { want=-1; continue; }
                                for (int i=0;i<13;i++) longName[(part-1)*13+i]=(char)Word(p+LfnOffsets[i]);
                                want--;
                                continue;
                            }
                            string name=null;
                            if (want==0)
                            {
                                int check=0;
                                for(int i=0;i<11;i++) check=(((check>>1)|(check<<7))+data[p+i])&255;
                                int n=Array.IndexOf(longName,'\0');
                                if (check==sum) name=new string(longName,0,n<0?26:n);
                            }
                            want=-1;
                            if ((flags&8)!=0 || ((flags&16)!=0)!=findFolder) continue;
                            if (name==null)
                            {
                                name=Encoding.ASCII.GetString(data,p,8).TrimEnd(' ');
                                string ext=Encoding.ASCII.GetString(data,p+8,3).TrimEnd(' ');
                                if (ext.Length!=0) name+="."+ext;
                            }
                            name=name.ToUpperInvariant();
                            if (findFolder)
                            {
                                if (name!="CORES") continue;
                                folder=(uint)Word(p+26);
                                if (entry==4) folder|=((uint)Word(p+20)&4095)<<16;
                                return true;
                            }
                            if (name.Length<5) continue;
                            string stem=name.Substring(0,name.Length-4);
                            if (!ValidCore(stem)) continue;
                            if (name.EndsWith(".ELF",StringComparison.Ordinal)) modules.Add(stem);
                            if (names.Count<16 && name.EndsWith(".BIN",StringComparison.Ordinal))
                            { names.Add(stem); sizes.Add(Dword(p+28)); }
                        }
                    }
                    if (cluster==0) return true;
                    long at=(long)cluster*entry;
                    if (!Read(fat+at/Sector)) return false;
                    int offset=(int)(at%Sector);
                    cluster=entry==4 ? Dword(offset)&0x0fffffffu : (uint)Word(offset);
                    if (cluster>=(entry==4 ? 0x0ffffff8u : 0xfff8u)) return true;
                    if (cluster<2) return false;
                }
            }

            internal void List()
            {
                int count=names.Count;
                var reply=device.response;
                Array.Clear(reply,0,2+count*21);
                reply[0]=1;
                reply[1]=(byte)count;
                for (int i=0;i<count;i++)
                {
                    int p=2+i*21;
                    device.Text(names[i],p);
                    Put32(reply,p+16,sizes[i]);
                    if (modules.Contains(names[i])) reply[p+20]=1;
                }
                device.SendFrame(0xac,2+count*21);
            }
            internal bool HasModule(string name) { return modules.Contains(name); }
        }

        private void CoreCommand(byte command)
        {
            bool list=command==0x2c;
            string name=list ? null : ServiceName(4,15);
            string reason=null;
            if (!list && !ValidCore(name)) reason="bad core name";
            else if (CardHeld || owner.DemoActive || owner.LxActive || videoApp || PlayerApp || sectorCount!=0) reason="Tang SD busy";
            else if (!AcquireCard()) reason="Tang SD unavailable";
            else try
            {
                var files=new CoreCatalog(this);
                if (!files.Scan()) reason="cannot read CORES on Tang SD";
                else if (list) { files.List(); return; }
                else if (files.HasModule(name)) reason="core ELF not emulated";
                else
                {
                    // The firmware starts its generic control layer independently
                    // of whether the later FPGA load will succeed.
                    coreApp=true;
                    coreState=0;
                    response[0]=0;
                    SendFrame(0xad,1+Text("core\0"+"0.1\0",1));
                    return;
                }
            }
            finally { ReleaseCard(); }
            response[0]=(byte)(list ? 0 : 255);
            response[1]=0;
            int start=list ? 1 : 2;
            SendFrame((byte)(command|128),start+Text(reason+"\0",start));
        }

        private void CoreControl(byte command)
        {
            if (command==0x72)
            {
                response[0]=coreState;
                Put32(response,1,0);
                SendFrame(0xf2,5+Text(coreState==255 ? "external FPGA core not emulated\0" : "\0",5));
                return;
            }
            if (command==0x70)
            {
                bool start=size>=7 && size<=21 && frame[size-2]==0 && ValidCore(ServiceName(4,15));
                // No fabricated core version or success status for unknown images.
                if (start) coreState=255;
                Ack(command,start);
                return;
            }
            if (command==0x73 && coreState==0) coreState=3;
            Ack(command,true);
        }
    }
}
