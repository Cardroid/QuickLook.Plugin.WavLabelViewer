![QuickLook icon](https://user-images.githubusercontent.com/1687847/29485863-8cd61b7c-84e2-11e7-97d5-eacc2ba10d28.png)

# QuickLook.Plugin.WavLabelViewer

## Overview

![preview.png](./docs/preview.png)

## Installation

1. Install QuickLook from [MS Store](https://apps.microsoft.com/detail/9nv4bs3l1h4s), [Github](https://github.com/QL-Win/QuickLook/releases).
2. Go to [Release page](https://github.com/Cardroid/QuickLook.Plugin.WavLabelViewer/releases) and download the latest version.
3. Make sure that you have QuickLook running in the background. Go to your Download folder, and press <key>Spacebar</key> on the downloaded `.qlplugin` file.
4. Click the “Install” button in the popup window.
5. Restart QuickLook.
6. Select an audio or label file and press <key>Spacebar</key>.

## License

GPL-3.0 License. See [LICENSE](./LICENSE) for details.

## Additional Info

- 음원: wav, flac, mp3, m4a, aac, ogg, opus, wma, aiff 등을 지원합니다. 열 수 없는 음원은 QuickLook 기본 플레이어로 열립니다.
- 라벨: .lab(HTK, Audacity), .TextGrid를 지원합니다. Audacity .txt는 같은 이름의 음원이 있을 때만 엽니다.
- 이름이 같은 음원과 라벨을 함께 표시하고, 라벨이 없으면 음향 시각화만 표시합니다.
- 파형, 스펙트로그램, 멜 스펙트로그램을 골라 볼 수 있습니다.
- 음원과 라벨 파일을 이 플러그인과 QuickLook 기본 뷰어(미디어 플레이어, 텍스트 뷰어) 중 어디로 열지 각각 고를 수 있습니다. 설정(톱니바퀴)이나 창 제목 줄의 `⋯` 메뉴에서 바꾸며, `⋯` 메뉴는 기본 뷰어로 연 창에도 나타납니다.

### 조작

| 입력 | 동작 |
| --- | --- |
| 휠 / Shift+휠 | 확대·축소 / 좌우 이동 |
| 끌기 / 클릭 | 좌우 이동 / 재생 위치 이동 |
| Space / Esc | 재생·멈춤 / 닫기 (탐색기에 포커스가 있어도 동작) |
| 경계 끌기, 라벨 더블클릭 | 경계 이동, 이름 바꾸기 (편집 중) |
| Alt+←/→, Alt+Shift+←/→ | 끝 경계, 시작 경계를 5 ms 이동 (편집 중) |
| S, M, F2, Delete | 나누기, 합치기, 이름 바꾸기, 삭제 (편집 중) |
| Ctrl+Z, Ctrl+Y, Ctrl+S | 실행 취소, 다시 실행, 저장 (편집 중) |

- 저는 데이터 검수가 너무 힘듭니다. 그래서 만들었습니다.
- 버그 리포트는 언제나 환영합니다.