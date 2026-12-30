import java.util.Properties

plugins { id("com.android.application") }

// 署名の鍵はリポジトリに入れない（README を参照）。無いときは試し用の鍵になる
val sign = Properties().apply {
    val f = file(System.getenv("MPA_SIGN") ?: "../sign.properties")
    if (f.exists()) f.inputStream().use { load(it) }
}

android {
    namespace = "mp"
    compileSdk = 37
    defaultConfig {
        applicationId = "io.github.bibilimiter.mediaplayer"
        minSdk = 30
        targetSdk = 37
        versionCode = 10000
        versionName = "1.0.0"
    }
    signingConfigs {
        if (sign.isNotEmpty()) create("own") {
            storeFile = file(sign.getProperty("file")); storePassword = sign.getProperty("password")
            keyAlias = sign.getProperty("alias"); keyPassword = sign.getProperty("password")
        }
    }
    buildTypes {
        // Pixel は arm64 だけでよい。debug（x86_64）は PC の上の仮のスマホで試す用
        debug { ndk { abiFilters += "x86_64" } }
        release {
            isMinifyEnabled = false // 縮めると、VLC と JNA が名前で呼ぶ所がこわれる
            ndk { abiFilters += "arm64-v8a" }
            signingConfig = signingConfigs.findByName("own") ?: signingConfigs.getByName("debug")
        }
    }
    packaging { jniLibs { useLegacyPackaging = true } } // APK を小さくする
    compileOptions { sourceCompatibility = JavaVersion.VERSION_17; targetCompatibility = JavaVersion.VERSION_17 }
    lint { checkReleaseBuilds = false }
}

dependencies {
    implementation("org.videolan.android:libvlc-all:3.7.8")
    implementation("net.java.dev.jna:jna:5.19.1@aar")
    implementation("androidx.recyclerview:recyclerview:1.4.0")
}
