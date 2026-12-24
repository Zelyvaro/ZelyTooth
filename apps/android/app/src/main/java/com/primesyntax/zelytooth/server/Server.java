package com.primesyntax.zelytooth.server;

import android.net.LocalServerSocket;
import android.net.LocalSocket;

import java.io.DataInputStream;
import java.io.IOException;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.NetworkInterface;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.Collections;

/**
 * Service lancé par le logiciel Windows via ADB :
 * CLASSPATH=/data/local/tmp/zelytooth.apk app_process / com.primesyntax.zelytooth.server.Server <version> [--tcp <jeton>]
 *
 * Il tourne avec les droits « shell » d'ADB, ce qui lui permet de lire /dev/input sans root
 * et de prendre l'exclusivité des manettes / claviers / souris Bluetooth.
 * USB : socket locale « zelytooth », que le PC ouvre par adb forward.
 * Wi-Fi (--tcp) : socket TCP directe sur le réseau local (pas de tunnel ADB sur le chemin des entrées) ;
 * le PC doit d'abord envoyer le jeton qu'il a passé en argument.
 * Une seule session : à la déconnexion du PC, le service s'arrête et rend les appareils au téléphone.
 */
public final class Server {
    public static final String SOCKET = "zelytooth";
    /** DSCP 46 : file « voix » du Wi-Fi (WMM), la plus prioritaire. */
    static final int TOS_VOICE = 0xB8;

    private Server() {}

    public static void main(String[] args) {
        String version = args.length > 0 ? args[0] : "?";
        if ("--probe".equals(version)) { Inputs.dump(); System.exit(0); return; }
        if (args.length > 2 && "--tcp".equals(args[1])) { tcp(version, args[2]); return; }
        LocalServerSocket server;
        try {
            server = new LocalServerSocket(SOCKET);
        } catch (IOException e) {
            System.err.println("zelytooth: socket occupé");
            System.exit(2);
            return;
        }
        System.out.println("zelytooth: prêt " + version);
        System.out.flush();
        Status.send(false, null, null);
        try {
            LocalSocket client = server.accept();
            new Session(client.getInputStream(), client.getOutputStream(), client, version, false).run();
        } catch (Throwable t) {
            System.err.println("zelytooth: " + t);
        } finally {
            Status.send(false, null, null);
            Status.drain();
            System.exit(0);
        }
    }

    private static void tcp(String version, String token) {
        ServerSocket server;
        try {
            server = new ServerSocket(0, 4);
            server.setSoTimeout(20000);
        } catch (IOException e) {
            System.err.println("zelytooth: port réseau indisponible");
            System.exit(2);
            return;
        }
        System.out.println("zelytooth: prêt " + version + " tcp " + server.getLocalPort() + " " + addresses());
        System.out.flush();
        Status.link = "wifi";
        Status.send(false, null, null);
        byte[] want = token.getBytes(StandardCharsets.UTF_8);
        try {
            while (true) {
                Socket s = server.accept(); // 20 s sans PC : on s'arrête
                try {
                    s.setTcpNoDelay(true);
                    s.setTrafficClass(TOS_VOICE);
                    s.setSoTimeout(3000);
                    byte[] got = new byte[want.length];
                    new DataInputStream(s.getInputStream()).readFully(got);
                    if (!MessageDigest.isEqual(got, want)) { s.close(); continue; }
                } catch (IOException e) {
                    try { s.close(); } catch (IOException ignored) { }
                    continue;
                }
                server.close();
                // Battements toutes les secondes dans les deux sens : 5 s sans rien = Wi-Fi perdu.
                s.setSoTimeout(5000);
                new Session(s.getInputStream(), s.getOutputStream(), s, version, true).run();
                break;
            }
        } catch (Throwable t) {
            System.err.println("zelytooth: " + t);
        } finally {
            Status.send(false, null, null);
            Status.drain();
            System.exit(0);
        }
    }

    /** Adresses IPv4 du téléphone (Wi-Fi d'abord), séparées par des virgules. */
    private static String addresses() {
        StringBuilder wlan = new StringBuilder(), other = new StringBuilder();
        try {
            for (NetworkInterface ni : Collections.list(NetworkInterface.getNetworkInterfaces())) {
                if (!ni.isUp() || ni.isLoopback()) continue;
                for (InetAddress a : Collections.list(ni.getInetAddresses())) {
                    if (!(a instanceof Inet4Address)) continue;
                    StringBuilder sb = ni.getName().startsWith("wlan") ? wlan : other;
                    if (sb.length() > 0) sb.append(',');
                    sb.append(a.getHostAddress());
                }
            }
        } catch (Exception ignored) { }
        if (other.length() > 0) { if (wlan.length() > 0) wlan.append(','); wlan.append(other); }
        return wlan.length() == 0 ? "-" : wlan.toString();
    }
}
