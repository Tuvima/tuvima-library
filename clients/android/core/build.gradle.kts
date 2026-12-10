plugins {
    id("com.android.library")
}

android {
    namespace = "com.tuvima.library.core"
    compileSdk = 37

    defaultConfig {
        minSdk = 28
        consumerProguardFiles("consumer-rules.pro")
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

kotlin { jvmToolchain(17) }

dependencies {
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.10.2")
    // The chat room's WebSocket (spec watch-together-v5 WP8; Apache 2.0). Only OkHttpChatSocketFactory uses it.
    implementation("com.squareup.okhttp3:okhttp:4.12.0")
    testImplementation("junit:junit:4.13.2")
    // Android's own org.json (Apache-2.0) for JVM tests; the SDK jar only has stubs that throw "not mocked".
    testImplementation("com.vaadin.external.google:android-json:0.0.20131108.vaadin1")
}
