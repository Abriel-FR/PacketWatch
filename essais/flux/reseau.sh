#!/bin/sh
# Réseau d'essai dans WSL2 : Windows -> R1 (WSL) -> R2 -> R3 (pare-feu) -> R4 -> serveur 10.77.4.10 (saut 5).
# Retour long pour l'asymétrie : serveur -> X1..X6 -> R1, vers 10.77.4.11 seulement.
set -e
apk add --no-cache iproute2 iptables python3 tcpdump >/dev/null
sysctl -qw net.ipv4.ip_forward=1 net.ipv4.conf.all.rp_filter=0 net.ipv4.conf.default.rp_filter=0 net.ipv4.icmp_ratelimit=0
WIN=$(ip route | awk '/^default/{print $3}')
ns() { ip netns add $1; ip netns exec $1 sysctl -qw net.ipv4.ip_forward=1 net.ipv4.conf.all.rp_filter=0 net.ipv4.conf.default.rp_filter=0 net.ipv4.icmp_ratelimit=0; ip -n $1 link set lo up; }
for n in r2 r3 r4 srv x1 x2 x3 x4 x5 x6; do ns $n; done
# lien nsA ipA nsB ipB ("-" = espace principal)
link() {
  v=v$5; ip link add ${v}a type veth peer name ${v}b
  if [ $1 = - ]; then ip addr add $2/24 dev ${v}a; ip link set ${v}a up
  else ip link set ${v}a netns $1; ip -n $1 addr add $2/24 dev ${v}a; ip -n $1 link set ${v}a up; fi
  ip link set ${v}b netns $3; ip -n $3 addr add $4/24 dev ${v}b; ip -n $3 link set ${v}b up
}
link -  10.77.1.1 r2  10.77.1.2 1
link r2 10.77.2.1 r3  10.77.2.2 2
link r3 10.77.3.1 r4  10.77.3.2 3
link r4 10.77.4.1 srv 10.77.4.10 4
ip -n srv addr add 10.77.4.11/24 dev v4b
ip route add 10.77.0.0/20 via 10.77.1.2
ip -n r2 route add default via 10.77.1.1; ip -n r2 route add 10.77.4.0/24 via 10.77.2.2
ip -n r3 route add default via 10.77.2.1; ip -n r3 route add 10.77.4.0/24 via 10.77.3.2
ip -n r4 route add default via 10.77.3.1
ip -n srv route add default via 10.77.4.1
# branche de retour
link srv 10.77.21.1 x1 10.77.21.2 21
link x1 10.77.22.1 x2 10.77.22.2 22
link x2 10.77.23.1 x3 10.77.23.2 23
link x3 10.77.24.1 x4 10.77.24.2 24
link x4 10.77.25.1 x5 10.77.25.2 25
link x5 10.77.26.1 x6 10.77.26.2 26
link -  10.77.27.1 x6 10.77.27.2 27
for i in 1 2 3 4 5; do ip -n x$i route add default via 10.77.2$((i+1)).2; done
ip -n x6 route add default via 10.77.27.1
ip -n srv route add default via 10.77.21.2 table 100
ip -n srv rule add from 10.77.4.11 table 100
# règles
R3="ip netns exec r3 iptables -A FORWARD -p tcp"
$R3 --dport 1433 -j DROP
$R3 --dport 3389 -j REJECT --reject-with tcp-reset
$R3 --dport 1521 -j REJECT --reject-with icmp-admin-prohibited
ip netns exec srv iptables -A INPUT -p tcp --dport 5432 -j DROP
ip netns exec r2 iptables -A OUTPUT -p icmp --icmp-type time-exceeded -m comment --comment muet -j ACCEPT
for p in 443 1433 3389 1521 5432; do
  ip netns exec srv python3 -c "
import socket
s=socket.socket();s.setsockopt(1,2,1);s.bind(('0.0.0.0',$p));s.listen(64)
while True:
  c,a=s.accept();c.close()" >/dev/null 2>&1 &
done
sleep 2
echo "reseau pret, Windows=$WIN"
ip netns exec srv ping -c1 -W2 $WIN || true
ip -4 -o addr show eth0 | awk '{print $4}' | cut -d/ -f1 > /mnt/c/ip.txt
tcpdump -ni eth0 -c 60 'icmp[0]==11 or icmp[0]==3 or (tcp[tcpflags] & (tcp-syn|tcp-rst) != 0)' > /mnt/c/trace.txt 2>&1 &
touch /tmp/pret
sleep 1800
