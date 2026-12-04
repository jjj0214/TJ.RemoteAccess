// SPDX-License-Identifier: GPL-2.0-or-later
// Direct-only ICE/DTLS/SCTP carrier for the existing TJRA TLS session.
// The directory never receives application data. No TURN configuration exists.
package main

import (
    "context"
    "encoding/binary"
    "encoding/json"
    "errors"
    "fmt"
    "io"
    "net"
    "os"
    "strconv"
    "strings"
    "sync"
    "time"

    "github.com/pion/ice/v4"
    "github.com/pion/webrtc/v4"
)

const maxControl = 65536
const maxSdp = 16384
const chunkSize = 16 * 1024
const channelLabel = "tjra-direct-v1"

type control struct {
    Kind string
    Sdp string
    Stun string
}

func readControl(r io.Reader) (control, error) {
    var result control
    var length [4]byte
    if _, err := io.ReadFull(r, length[:]); err != nil { return result, err }
    size := binary.BigEndian.Uint32(length[:])
    if size == 0 || size > maxControl { return result, errors.New("invalid control length") }
    payload := make([]byte, size)
    if _, err := io.ReadFull(r, payload); err != nil { return result, err }
    if err := json.Unmarshal(payload, &result); err != nil { return result, err }
    if len(result.Sdp) > maxSdp || len(result.Stun) > 255 { return result, errors.New("control too large") }
    return result, nil
}

func writeAll(w io.Writer, b []byte) error {
    for len(b) != 0 {
        n, err := w.Write(b)
        if err != nil { return err }
        if n <= 0 { return io.ErrShortWrite }
        b = b[n:]
    }
    return nil
}

func writeControl(w io.Writer, c control) error {
    payload, err := json.Marshal(c)
    if err != nil { return err }
    if len(payload) == 0 || len(payload) > maxControl { return errors.New("invalid control size") }
    var length [4]byte
    binary.BigEndian.PutUint32(length[:], uint32(len(payload)))
    if err = writeAll(w, length[:]); err != nil { return err }
    return writeAll(w, payload)
}

func validateStun(s string) error {
    if len(s) > 255 || !strings.HasPrefix(s, "stun:") { return errors.New("STUN only") }
    host, port, err := net.SplitHostPort(s[5:])
    if err != nil || len(host) == 0 { return errors.New("invalid STUN address") }
    for _, c := range host {
        if !(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '.' || c == '-') {
            return errors.New("invalid STUN host")
        }
    }
    p, err := strconv.Atoi(port)
    if err != nil || p < 1 || p > 65535 { return errors.New("invalid STUN port") }
    return nil
}

func directIP(ip net.IP) bool {
    return ip.To4() != nil && !ip.IsUnspecified() && !ip.IsLoopback() &&
        !ip.IsMulticast() && !ip.IsLinkLocalUnicast() && !ip.IsLinkLocalMulticast()
}

func validateSDP(sdp string, localTest bool) error {
    if len(sdp) == 0 || len(sdp) > maxSdp { return errors.New("invalid SDP length") }
    for _, c := range sdp {
        if c != '\r' && c != '\n' && (c < 32 || c > 126) { return errors.New("invalid SDP text") }
    }
    media, candidates := 0, 0
    fingerprint, ufrag, password := false, false, false
    for _, raw := range strings.Split(sdp, "\n") {
        line := strings.TrimSuffix(raw, "\r")
        switch {
        case strings.HasPrefix(line, "m="):
            media++
            if !strings.HasPrefix(line, "m=application ") || !strings.Contains(line, "UDP/DTLS/SCTP") {
                return errors.New("only data channel permitted")
            }
        case strings.HasPrefix(line, "a=fingerprint:sha-256 "): fingerprint = true
        case strings.HasPrefix(line, "a=ice-ufrag:"): ufrag = true
        case strings.HasPrefix(line, "a=ice-pwd:"): password = true
        case strings.HasPrefix(line, "a=candidate:"):
            candidates++
            fields := strings.Fields(line)
            if len(fields) < 8 || !strings.EqualFold(fields[2], "udp") || fields[6] != "typ" ||
                fields[7] != "host" && fields[7] != "srflx" && fields[7] != "prflx" {
                return errors.New("non-direct candidate prohibited")
            }
            ip := net.ParseIP(fields[4])
            p, err := strconv.Atoi(fields[5])
            if ip == nil || (!directIP(ip) && !(localTest && ip.IsLoopback())) || err != nil || p < 1 || p > 65535 {
                return errors.New("invalid candidate address")
            }
        }
    }
    if media != 1 || candidates < 1 || candidates > 64 || !fingerprint || !ufrag || !password {
        return errors.New("incomplete direct ICE description")
    }
    return nil
}

// Detached DataChannel preserves SCTP message boundaries. Adapt it into an
// ordinary bounded byte stream without losing the remainder of short reads.
type stream struct {
    raw interface {
        io.ReadWriteCloser
        SetReadDeadline(time.Time) error
        SetWriteDeadline(time.Time) error
    }
    pending []byte
    buf [chunkSize]byte
    rmu sync.Mutex
    wmu sync.Mutex
}

func (s *stream) Read(p []byte) (int, error) {
    s.rmu.Lock()
    defer s.rmu.Unlock()
    if len(p) == 0 { return 0, nil }
    if len(s.pending) == 0 {
        n, err := s.raw.Read(s.buf[:])
        if err != nil { return 0, err }
        if n <= 0 { return 0, io.ErrNoProgress }
        s.pending = s.buf[:n]
    }
    n := copy(p, s.pending)
    s.pending = s.pending[n:]
    return n, nil
}

func (s *stream) Write(p []byte) (int, error) {
    s.wmu.Lock()
    defer s.wmu.Unlock()
    total := 0
    for len(p) > 0 {
        size := min(len(p), chunkSize)
        if err := s.raw.SetWriteDeadline(time.Now().Add(30*time.Second)); err != nil { return total, err }
        n, err := s.raw.Write(p[:size])
        total += n
        if err != nil { return total, err }
        if n != size { return total, io.ErrShortWrite }
        p = p[size:]
    }
    return total, nil
}

type opened struct {
    s *stream
    err error
}

func awaitChannel(ctx context.Context, result <-chan opened) (*stream, error) {
    select {
    case event := <-result: return event.s, event.err
    case <-ctx.Done(): return nil, ctx.Err()
    }
}

func observe(dc *webrtc.DataChannel, result chan<- opened) {
    dc.OnClose(func() { fmt.Fprintln(os.Stderr, "TJRA_CHANNEL closed") })
    dc.OnError(func(error) { fmt.Fprintln(os.Stderr, "TJRA_CHANNEL error") })
    dc.OnOpen(func() {
        fmt.Fprintln(os.Stderr, "TJRA_CHANNEL open")
        raw, err := dc.DetachWithDeadline()
        if err != nil { select { case result <- opened{err:err}: default: }; return }
        select {
        case result <- opened{s:&stream{raw:raw}}:
        default: _ = raw.Close()
        }
    })
}

func gather(ctx context.Context, pc *webrtc.PeerConnection, description webrtc.SessionDescription) error {
    done := webrtc.GatheringCompletePromise(pc)
    if err := pc.SetLocalDescription(description); err != nil { return err }
    select { case <-done: return nil; case <-ctx.Done(): return ctx.Err() }
}

func directPair(pc *webrtc.PeerConnection) error {
    if pc.SCTP() == nil || pc.SCTP().Transport() == nil || pc.SCTP().Transport().ICETransport() == nil {
        return errors.New("missing ICE transport")
    }
    pair, err := pc.SCTP().Transport().ICETransport().GetSelectedCandidatePair()
    if err != nil { return err }
    if pair == nil || pair.Local == nil || pair.Remote == nil { return errors.New("missing ICE pair") }
    if pair.Local.Typ == webrtc.ICECandidateTypeRelay || pair.Remote.Typ == webrtc.ICECandidateTypeRelay {
        return errors.New("relay candidate prohibited")
    }
    return nil
}

// localTest is only callable by tests within this package. No flag enables
// it on the installed executable, and no public STUN endpoint is hardcoded.
func run(ctx context.Context, input io.Reader, output io.Writer, localTest bool) error {
    first, err := readControl(input)
    if err != nil { return err }
    if first.Kind != "offer" && first.Kind != "answer" { return errors.New("invalid first control") }
    if first.Kind == "offer" && first.Sdp != "" { return errors.New("offer input includes SDP") }
    if !localTest || first.Stun != "" {
        if err := validateStun(first.Stun); err != nil { return err }
    }
    if first.Kind == "answer" {
        if err := validateSDP(first.Sdp, localTest); err != nil { return err }
    }
    settings := webrtc.SettingEngine{}
    settings.SetNetworkTypes([]webrtc.NetworkType{webrtc.NetworkTypeUDP4})
    settings.SetICEMulticastDNSMode(ice.MulticastDNSModeDisabled)
    settings.SetIncludeLoopbackCandidate(localTest)
    settings.SetIPFilter(func(ip net.IP) bool { return directIP(ip) || localTest && ip.IsLoopback() })
    settings.DetachDataChannels()
    settings.EnableDataChannelBlockWrite(true)
    api := webrtc.NewAPI(webrtc.WithSettingEngine(settings))
    cfg := webrtc.Configuration{}
    if first.Stun != "" { cfg.ICEServers = []webrtc.ICEServer{{URLs: []string{first.Stun}}} }
    pc, err := api.NewPeerConnection(cfg)
    if err != nil { return err }
    defer pc.Close()
    pc.OnICEConnectionStateChange(func(state webrtc.ICEConnectionState) {
        fmt.Fprintln(os.Stderr, "TJRA_ICE "+state.String())
    })
    pc.OnConnectionStateChange(func(state webrtc.PeerConnectionState) {
        fmt.Fprintln(os.Stderr, "TJRA_PEER "+state.String())
    })
    phase, cancel := context.WithTimeout(ctx, 85*time.Second)
    defer cancel()
    ready := make(chan opened, 1)
    if first.Kind == "offer" {
        dc, err := pc.CreateDataChannel(channelLabel, nil)
        if err != nil { return err }
        observe(dc, ready)
        offer, err := pc.CreateOffer(nil)
        if err != nil { return err }
        if err = gather(phase,pc,offer); err != nil { return err }
        if err = validateSDP(pc.LocalDescription().SDP, localTest); err != nil { return err }
        if err = writeControl(output,control{Kind:"offer",Sdp:pc.LocalDescription().SDP}); err != nil { return err }
        // The owning process terminates this child on negotiation timeout.
        answer, err := readControl(input)
        if err != nil { return err }
        if answer.Kind != "answer" || answer.Stun != "" { return errors.New("invalid answer control") }
        if err = validateSDP(answer.Sdp,localTest); err != nil { return err }
        if err = pc.SetRemoteDescription(webrtc.SessionDescription{Type:webrtc.SDPTypeAnswer,SDP:answer.Sdp}); err != nil { return err }
    } else {
        pc.OnDataChannel(func(dc *webrtc.DataChannel) {
            if dc.Label() != channelLabel || !dc.Ordered() || dc.MaxRetransmits()!=nil || dc.MaxPacketLifeTime()!=nil {
                _ = dc.Close()
                select { case ready <- opened{err:errors.New("unexpected channel")}: default: }
                return
            }
            observe(dc,ready)
        })
        if err = pc.SetRemoteDescription(webrtc.SessionDescription{Type:webrtc.SDPTypeOffer,SDP:first.Sdp}); err != nil { return err }
        answer, err := pc.CreateAnswer(nil)
        if err != nil { return err }
        if err = gather(phase,pc,answer); err != nil { return err }
        if err = validateSDP(pc.LocalDescription().SDP, localTest); err != nil { return err }
        if err = writeControl(output,control{Kind:"answer",Sdp:pc.LocalDescription().SDP}); err != nil { return err }
    }
    channel, err := awaitChannel(phase,ready)
    if err != nil { return err }
    defer channel.raw.Close()
    if err = directPair(pc); err != nil { return err }
    cancel() // negotiation deadline is not the established session lifetime
    if err = writeControl(output,control{Kind:"direct"}); err != nil { return err }
    // Exactly one writer and reader; bounded buffers and SCTP backpressure.
    // Any EOF/error ends the child and closes the peer. No reconnection or relay.
    done := make(chan error,2)
    reportEnd := func(direction string, e error) {
        // Fixed diagnostic codes only; no network address or payload.
        var timeout net.Error
        if errors.As(e, &timeout) && timeout.Timeout() {
            fmt.Fprintln(os.Stderr, "TJRA_CARRIER "+direction+"-timeout")
        } else {
            fmt.Fprintln(os.Stderr, "TJRA_CARRIER "+direction+"-ended")
        }
        done <- e
    }
    go func(){ _, e := io.CopyBuffer(channel,input,make([]byte,chunkSize)); reportEnd("write",e) }()
    go func(){ _, e := io.CopyBuffer(output,channel,make([]byte,chunkSize)); reportEnd("read",e) }()
    select {
    case err = <-done: return err
    case <-ctx.Done(): fmt.Fprintln(os.Stderr, "TJRA_CARRIER canceled"); return ctx.Err()
    }
}

func main() {
    if len(os.Args) != 1 { os.Exit(2) }
    if err := run(context.Background(),os.Stdin,os.Stdout,false); err != nil {
        // Do not print SDP, credentials, addresses or TLS payload.
        fmt.Fprintln(os.Stderr,"direct P2P carrier stopped")
        os.Exit(1)
    }
}
