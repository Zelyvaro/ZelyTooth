// Vibrations des manettes : le service (droits « shell », groupe input) écrit directement sur /dev/input/eventN.
#include <jni.h>
#include <errno.h>
#include <fcntl.h>
#include <string.h>
#include <unistd.h>
#include <sys/ioctl.h>
#include <linux/input.h>

JNIEXPORT jint JNICALL
Java_com_primesyntax_zelytooth_server_Rumble_open(JNIEnv *env, jclass cls, jstring jpath) {
    const char *path = (*env)->GetStringUTFChars(env, jpath, NULL);
    int fd = open(path, O_RDWR | O_CLOEXEC);
    (*env)->ReleaseStringUTFChars(env, jpath, path);
    return fd;
}

static void play(int fd, int id, int value) {
    struct input_event ev;
    memset(&ev, 0, sizeof ev);
    ev.type = EV_FF;
    ev.code = (unsigned short) id;
    ev.value = value;
    (void) !write(fd, &ev, sizeof ev);
}

/**
 * Règle la vibration (0-65535 par moteur). Durée infinie, comme XInput : elle dure jusqu'à la valeur suivante.
 * Renvoie l'identifiant de l'effet à réutiliser, ou -1.
 */
JNIEXPORT jint JNICALL
Java_com_primesyntax_zelytooth_server_Rumble_set(JNIEnv *env, jclass cls, jint fd, jint id, jint strong, jint weak) {
    if (fd < 0) return -1;
    if (strong == 0 && weak == 0) {
        if (id >= 0) play(fd, id, 0);
        return id;
    }
    struct ff_effect e;
    memset(&e, 0, sizeof e);
    e.type = FF_RUMBLE;
    e.id = (short) id;
    e.u.rumble.strong_magnitude = (unsigned short) strong;
    e.u.rumble.weak_magnitude = (unsigned short) weak;
    e.replay.length = 0;
    if (ioctl(fd, EVIOCSFF, &e) < 0) {
        if (id < 0) return -1;
        e.id = -1;
        if (ioctl(fd, EVIOCSFF, &e) < 0) return -1;
    }
    play(fd, e.id, 1);
    return e.id;
}

JNIEXPORT void JNICALL
Java_com_primesyntax_zelytooth_server_Rumble_close(JNIEnv *env, jclass cls, jint fd) {
    if (fd >= 0) close(fd);
}
