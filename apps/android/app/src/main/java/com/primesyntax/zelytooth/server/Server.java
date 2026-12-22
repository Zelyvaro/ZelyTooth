package com.primesyntax.zelytooth.server;

import android.net.LocalServerSocket;
import android.net.LocalSocket;

import java.io.IOException;

/**
 * Service lancé par le logiciel Windows via ADB :
 * CLASSPATH=/data/local/tmp/zelytooth.apk app_process / com.primesyntax.zelytooth.server.Server <version>
 *
 * Il tourne avec les droits « shell » d'ADB, ce qui lui permet de lire /dev/input sans root
 * et de prendre l'exclusivité des manettes / claviers / souris Bluetooth.
 * Une seule session : à la déconnexion du PC, le service s'arrête et rend les appareils au téléphone.
 */
public final class Server {
    public static final String SOCKET = "zelytooth";

    private Server() {}

    public static void main(String[] args) {
        String version = args.length > 0 ? args[0] : "?";
        if ("--probe".equals(version)) { Inputs.dump(); System.exit(0); return; }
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
            new Session(client, version).run();
        } catch (Throwable t) {
            System.err.println("zelytooth: " + t);
        } finally {
            Status.send(false, null, null);
            Status.drain();
            System.exit(0);
        }
    }
}
