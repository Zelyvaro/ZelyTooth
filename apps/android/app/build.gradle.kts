import java.util.Properties

plugins {
    id("com.android.application")
}

// Version unique, partagée avec le logiciel Windows (gradle.properties ← scripts/release.py).
val appVersion = (project.findProperty("relais.version") as String?) ?: "0.1.0"
val parts = appVersion.substringBefore('-').split('.').map { it.toIntOrNull() ?: 0 }
val appVersionCode = parts[0] * 10_000 + parts.getOrElse(1) { 0 } * 100 + parts.getOrElse(2) { 0 }

// Clé de signature hors du dépôt : ../../signing/android.properties.
val signingProps = Properties().apply {
    val f = rootProject.file("../../signing/android.properties")
    if (f.exists()) f.inputStream().use { load(it) }
}
val keystorePath = System.getenv("RELAIS_KEYSTORE") ?: signingProps.getProperty("storeFile")?.let { rootProject.file("../../signing/$it").path }
val keystorePassword = System.getenv("RELAIS_KEYSTORE_PASSWORD") ?: signingProps.getProperty("password")
val canSign = keystorePath != null && keystorePassword != null && file(keystorePath).exists()

android {
    namespace = "com.primesyntax.relais"
    compileSdk = 36

    defaultConfig {
        applicationId = "com.primesyntax.relais"
        minSdk = 26
        targetSdk = 36
        versionCode = appVersionCode
        versionName = appVersion
    }

    signingConfigs {
        if (canSign) {
            create("release") {
                storeFile = file(keystorePath!!)
                storePassword = keystorePassword
                keyAlias = "relais"
                keyPassword = keystorePassword
            }
        }
    }

    buildTypes {
        release {
            // Pas de R8 : le service lancé par app_process (classe Server) doit rester intact.
            isMinifyEnabled = false
            signingConfig = if (canSign) signingConfigs.getByName("release") else signingConfigs.getByName("debug")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    buildFeatures {
        buildConfig = true
    }
    lint {
        abortOnError = false
        checkReleaseBuilds = false
    }
}
