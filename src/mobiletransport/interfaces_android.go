package mobiletransport

import (
	"encoding/json"
	"net"
	"sync"

	"tailscale.com/net/netmon"
)

// Android app UIDs cannot enumerate interfaces using netlink. Ask the
// platform for a fresh snapshot on each tsnet link-monitor poll.
type Interfaces interface{ Snapshot() string }

var register sync.Once

func RegisterInterfaces(source Interfaces) {
	register.Do(func() {
		netmon.RegisterInterfaceGetter(func() ([]netmon.Interface, error) {
			var rows []struct {
				Name       string
				Index, MTU int
				Loopback   bool
				Addresses  []string
			}
			if err := json.Unmarshal([]byte(source.Snapshot()), &rows); err != nil {
				return nil, err
			}
			var result []netmon.Interface
			for _, row := range rows {
				flags := net.FlagUp | net.FlagRunning
				if row.Loopback {
					flags |= net.FlagLoopback
				}
				addrs := make([]net.Addr, 0, len(row.Addresses))
				for _, s := range row.Addresses {
					ip, network, err := net.ParseCIDR(s)
					if err != nil {
						continue
					}
					network.IP = ip
					addrs = append(addrs, network)
				}
				result = append(result, netmon.Interface{Interface: &net.Interface{Name: row.Name, Index: row.Index, MTU: row.MTU, Flags: flags}, AltAddrs: addrs})
			}
			return result, nil
		})
	})
}
