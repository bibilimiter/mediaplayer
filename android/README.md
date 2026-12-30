# MediaPlayer Android版

Android 専用の動画プレイヤー（Kotlin ＋ libvlc）。ブラウザ版・Windows 版とは別のアプリで、互いに影響しない。見た目の値は `../windows/Look.cs` と同じ。
使い方は [dist/使い方.txt](dist/使い方.txt)。

## 組み立て

Android SDK（platform 37）と Gradle 9 以上、JDK 17 以上。

    gradle assembleRelease      # app/build/outputs/apk/release/app-release.apk（arm64 だけ）
    gradle assembleDebug        # 試し用（PC の上の仮のスマホでも動く）

- 署名の鍵はリポジトリに入れない。`sign.properties`（file・password・alias の3行）を android/ に置くか、環境変数 `MPA_SIGN` でその場所を渡す。
  鍵が変わると、上から入れ直せなくなる（一度消すと、続きの記録も消える）。
- 版を上げるときは `app/build.gradle.kts` の versionCode も増やす。
- `Vlc.kt` の `ptr` と `compressor` は、libvlc 3.0 の中の作りに合わせている。libvlc の版を上げるときは確かめる。
- `isMinifyEnabled` は切ったまま（VLC と JNA が名前で呼ぶため）。
- 字幕の文字は `assets/subtitle-jp.otf` だけを使わせている。Android の文字を全部調べさせると、最初の再生が始まるまで何分もかかるため。作り方は `tools/`。
- 字幕ファイルは自分で探して付ける（`PlayerActivity.addSubs`）。VLC まかせだと、日本語の名前を見分けられず別の動画の字幕まで付く。
- `.ts` の字幕ファイルは `Subs.kt` が自分で出す。VLC では `.ts` に字幕ファイルを付けると、絵と音が止まる。
- 仮のスマホ（Android 17）では、映像の回路での再生が Android 側に断られて、自動で回路なしに切りかわる。回路での再生は実機で確かめること。

ライセンスは GPL-2.0-or-later。
