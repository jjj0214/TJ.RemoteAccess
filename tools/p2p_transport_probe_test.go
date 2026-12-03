// SPDX-License-Identifier: GPL-2.0-or-later
// Exercise the actual sidecar protocol and ordered binary stream, locally only.
package main

import (
    "bytes"
    "context"
    "crypto/rand"
    "encoding/binary"
    "io"
    "net"
    "strings"
    "testing"
    "time"
)

func TestControlLimitsAndDirectOnly(t *testing.T) {
    for _, v := range []string{"turn:host:3478","turns:host:5349","stun:host","stun:host:0","stun:user@host:3478","stun:host:3478?transport=tcp"} {
        if validateStun(v)==nil { t.Fatalf("accepted invalid STUN configuration: %s",v) }
    }
    if err:=validateStun("stun:example.org:3478");err!=nil {t.Fatal(err)}
    var b bytes.Buffer
    var n [4]byte
    binary.BigEndian.PutUint32(n[:],maxControl+1)
    b.Write(n[:])
    if _,err:=readControl(&b);err==nil {t.Fatal("accepted oversized control")}
    base:="v=0\r\nm=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\na=fingerprint:sha-256 AA\r\na=ice-ufrag:x\r\na=ice-pwd:y\r\na=candidate:1 1 udp 123 192.0.2.1 12345 typ host\r\n"
    if err:=validateSDP(base,false);err!=nil {t.Fatal(err)}
    for _, s:=range []string{strings.ReplaceAll(base,"typ host","typ relay"),strings.ReplaceAll(base," 192.0.2.1 "," 127.0.0.1 "),base+"m=audio 9 UDP/TLS/RTP/SAVPF 0\r\n"} {
        if validateSDP(s,false)==nil {t.Fatal("accepted prohibited SDP")}
    }
}

func TestActualSidecarOrderedChannel(t *testing.T) {
    ctx,cancel:=context.WithTimeout(context.Background(),35*time.Second)
    defer cancel()
    // net.Pipe simulates the two inherited stdin/stdout pairs without
    // launching a subprocess or making public network/STUN calls.
    left,sideA:=net.Pipe()
    right,sideB:=net.Pipe()
    defer left.Close()
    defer right.Close()
    defer sideA.Close()
    defer sideB.Close()
    deadline,_:=ctx.Deadline()
    for _, c:=range []net.Conn{left,right,sideA,sideB} {
        if err:=c.SetDeadline(deadline);err!=nil {t.Fatal(err)}
    }
    done:=make(chan error,2)
    go func(){defer sideA.Close();done<-run(ctx,sideA,sideA,true)}()
    go func(){defer sideB.Close();done<-run(ctx,sideB,sideB,true)}()
    if err:=writeControl(left,control{Kind:"offer"});err!=nil {t.Fatal(err)}
    offer,err:=readControl(left)
    if err!=nil||offer.Kind!="offer" {t.Fatalf("offer: %v",err)}
    if err=writeControl(right,control{Kind:"answer",Sdp:offer.Sdp});err!=nil {t.Fatal(err)}
    answer,err:=readControl(right)
    if err!=nil||answer.Kind!="answer" {t.Fatalf("answer: %v",err)}
    if err=writeControl(left,control{Kind:"answer",Sdp:answer.Sdp});err!=nil {t.Fatal(err)}
    for _,c:=range []net.Conn{left,right} {
        result,e:=readControl(c)
        if e!=nil||result.Kind!="direct" {t.Fatalf("direct connection not established: %v",e)}
    }
    for _,pair:=range [][2]net.Conn{{left,right},{right,left}} {
        payload:=make([]byte,1024*1024+37)
        if _,err=rand.Read(payload);err!=nil {t.Fatal(err)}
        writeDone:=make(chan error,1)
        go func(){writeDone<-writeAll(pair[0],payload)}()
        received:=make([]byte,len(payload))
        for pos:=0;pos<len(received); {
            size:=min(997,len(received)-pos)
            if _,err=io.ReadFull(pair[1],received[pos:pos+size]);err!=nil {t.Fatal(err)}
            pos+=size
        }
        if err=<-writeDone;err!=nil {t.Fatal(err)}
        if !bytes.Equal(payload,received) {t.Fatal("ordered stream corruption")}
    }
    left.Close()
    right.Close()
    for i:=0;i<2;i++ {
        select {case <-done:case <-ctx.Done():t.Fatal("carrier shutdown timeout")}
    }
}
