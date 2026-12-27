using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// <summary>What the helper answers on a made-up laptop.</summary>
internal static class PerfData
{
    public const double GB = 1073741824, MB = 1048576;

    public static JsonNode Perf() => JsonNode.Parse("""
    {"totals":{"disk":3,"net":1},
     "cpu":{"pct":23,"kernelPct":8,"speedGHz":2.83,"procs":301,"threads":4011,"handles":151234,"uptimeSec":93784,
            "perCore":[10,20,30,40,50,60,70,80],"perCoreKernel":[1,2,3,4,5,6,7,8]},
     "mem":{"total":17179869184,"used":11381663335,"avail":5798205849,"committed":15032385536,"commitLimit":19327352832,"cached":5368709120,
            "pagedPool":734003200,"nonPagedPool":524288000,"compressed":421527552,
            "composition":{"inUse":11166914969,"modified":214958080,"standby":5046586573,"free":751619277}},
     "disks":[{"id":"0","name":"Disk 0 (C:)","model":"Contoso SSD 512","type":"SSD","bus":"NVMe","activePct":3,"respMs":0.44,"readBps":1258291,"writeBps":61440,
               "capacity":512110190592,"formatted":511000000000,"systemDisk":true,"pageFile":true},
              {"id":"1","name":"Disk 1 (D:)","model":"Fabrikam HDD","type":"HDD","bus":"SATA","activePct":0,"respMs":0,"readBps":0,"writeBps":0,
               "capacity":2000398934016,"formatted":2000000000000,"systemDisk":false,"pageFile":false}],
     "nets":[{"id":"w","name":"Wi-Fi","adapter":"Contoso Wireless","kind":"Wi-Fi","connected":true,"sendBps":26000,"recvBps":412500,"ssid":"Home","connType":"802.11ax",
              "ipv4":"192.0.2.10","ipv6":"2001:db8::10","signal":62},
             {"id":"e","name":"Ethernet","adapter":"Fabrikam Gigabit","kind":"Ethernet","connected":false,"sendBps":0,"recvBps":0,"connType":"Ethernet",
              "why":{"ipv4":"The cable is not plugged in"}}],
     "static":{"cpu":{"name":"Contoso Core 8","baseGHz":1.2,"sockets":1,"cores":6,"logical":8,"virtualization":"Enabled","l1KB":544,"l2KB":4608,"l3KB":10240},
               "mem":{"speedMTs":4267,"slotsUsed":2,"slotsTotal":2,"formFactor":"SODIMM","hardwareReserved":209715200}}}
    """)!;

    public static JsonNode Gpu() => JsonNode.Parse("""
    {"gpus":[{"id":"g0","index":0,"kind":"gpu","name":"Contoso Graphics","pct":12,"dedicatedUsed":104857600,"dedicatedTotal":134217728,"sharedUsed":1181116006,"sharedTotal":8482560410,
              "driverVersion":"1.2.3","driverDate":"2026-03-09","directX":"12 (FL 12.1)","location":"PCI bus 0, device 2, function 0","reserved":0,
              "engines":[{"phys":0,"eng":0,"name":"3D","pct":12},{"phys":0,"eng":1,"name":"Copy","pct":1},{"phys":0,"eng":2,"name":"Video Encode","pct":0},
                         {"phys":0,"eng":3,"name":"Video Decode","pct":5},{"phys":0,"eng":4,"name":"Compute","pct":0}]},
             {"id":"n0","index":0,"kind":"npu","name":"Contoso Neural","pct":4,"sharedUsed":104857600,"sharedTotal":8482560410,"driverVersion":"9.9","driverDate":"2026-01-31","location":"PCI bus 0, device 11"}]}
    """)!;

    public static JsonElement El(this JsonNode n) { using var d = JsonDocument.Parse(n.ToJsonString()); return d.RootElement.Clone(); }
}
