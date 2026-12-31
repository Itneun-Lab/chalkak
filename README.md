# 찰칵

화면을 캡처하고 필요한 부분에 표시해 공유합니다.

[Windows x64 다운로드 · MSI](https://github.com/Itneun-Lab/chalkak/releases/latest)

![파일 탐색기에서 여행 사진 폴더를 빨간 사각형으로 표시하는 모습](.github/readme/editor.gif)

### 사진 폴더 알려 주기

1. 파일 탐색기에서 `Ctrl+Shift+S`를 누르고 폴더 목록을 드래그합니다.
2. **편집**을 열고 사각형(`R`)으로 **여행 사진** 폴더를 표시합니다.
3. **복사**를 누르고 채팅창에 붙여 넣습니다.

움직이는 화면은 `Ctrl+Shift+G`로 녹화를 시작하고 같은 키로 멈춥니다.

<details>
<summary>캡처 기능과 단축키</summary>

## 기능

- **캡처** — 창 안의 구획(목록·사이드바·웹 페이지 등)을 클릭하거나 드래그해서 원하는 부분을 찍고(창 전체는 제목줄을 클릭), 복사·편집·저장·화면에 고정합니다. 전체 화면과 지연 캡처(3·5·10초)는 캡처 화면 위쪽 막대에 있습니다.
- **반복 캡처** — 같은 영역을 정한 간격(1초~1분)마다, 또는 키를 누를 때마다 찍어 폴더에 바로 저장합니다. 화면이 그대로면 건너뛸 수 있습니다.
- **스크롤 캡처** — 긴 웹 페이지를 아래로 스크롤하며 한 장으로 이어 붙입니다.
- **텍스트 추출** — 고른 영역의 글자를 Windows 내장 글자 인식으로 읽어 클립보드에 복사합니다.
- **GIF 녹화** — 선택한 영역을 최대 1분 동안 녹화하고, 구간과 해상도를 골라 저장합니다. 커서 표시와 클릭 강조를 넣을 수 있습니다.
- **편집기** — 사각형·원(테두리 투명도·채우기)·화살표·펜·형광펜·텍스트·번호·모자이크·흐림·지우기(`X`, 주변 색 자동·팔레트 색 선택)·자르기. 결과를 75·50·25% 크기로 줄여 내보낼 수 있고, 고른 색과 두께는 다음에도 기억합니다.
- **저장 설정** — 파일 이름 규칙, 기본 형식(PNG·JPEG), JPEG 품질을 고르고, 영역 캡처를 복사할 때 저장 폴더에도 저장하게 할 수 있습니다.
- **최근 결과** — 저장한 파일과 이번 실행에서 복사·고정한 캡처를 다시 열거나 복사합니다.

## 기본 단축키

| 동작 | 키 |
| --- | --- |
| 캡처 (반복 캡처 중에는 한 장 더 찍기) | `Ctrl+Shift+S` |
| GIF 녹화 시작·정지 | `Ctrl+Shift+G` |
| 전체 화면·반복 캡처·스크롤 캡처·텍스트 추출 | 지정 안 함 (설정에서 지정) |

캡처 화면에서는 `R` 이전 영역, `Space` 정밀 선택, 우클릭 다시 선택, 더블클릭 바로 복사를 쓸 수 있습니다.

</details>

<details>
<summary>설치와 업데이트</summary>

## 설치

[최신 릴리스](https://github.com/Itneun-Lab/chalkak/releases/latest)에서 Windows 10·11 x64용 `Chalkak-Setup-<버전>.msi`를 내려받아 실행하고, 라이선스(MIT)에 동의한 뒤 설치하세요. 설치가 끝나면 시작 메뉴에서 찰칵을 엽니다.
설치 파일에는 .NET 런타임이 포함되어 있습니다. [릴리스](https://github.com/Itneun-Lab/chalkak/releases)에서 버전별 설치 파일과 SHA-256 검증 파일을 받을 수 있습니다.

## 업데이트

찰칵은 하루 한 번 [릴리스](https://github.com/Itneun-Lab/chalkak/releases)에서 새 버전을 확인합니다. **설정 > 업데이트**에서 방식을 고를 수 있습니다.

- **알림 후 설치** (기본) — 새 버전이 나오면 알림과 메인 창 왼쪽 아래 버튼으로 알려 줍니다. 누르면 받아서 설치하고 다시 켭니다. 그동안 화면 오른쪽 아래에 받은 비율과 설치에 걸린 시간이 보입니다.
- **자동 설치** — 미리 받아 두었다가, 캡처·녹화 중이 아니고 메인 창이 닫혀 있을 때 또는 찰칵을 종료할 때 설치합니다.
- **확인 안 함**

받은 설치 파일은 릴리스에 함께 올라간 SHA-256과 같을 때만 설치합니다. 관리자 권한이 필요 없고 설정은 그대로 남습니다.
MSI로 설치한 찰칵만 스스로 업데이트하고, 직접 빌드한 실행 파일은 새 버전을 알려 주기만 합니다.
확인할 때 GitHub에는 일반 웹 요청과 같은 정보(IP 주소, 찰칵 버전이 담긴 User-Agent)만 전달됩니다.

</details>

<details>
<summary>빌드와 배포</summary>

## 런타임을 포함하지 않고 직접 빌드한 경우의 실행 환경

- Windows 10 / Windows 11 (x64)
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64)

## 빌드

.NET 10 SDK가 필요합니다.

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

`dist\Chalkak.exe`가 만들어집니다. 설정은 `%LOCALAPPDATA%\Chalkak\settings.json`에 저장됩니다.

구조와 구현 메모는 [PROJECT_NOTES.md](PROJECT_NOTES.md)에 있습니다.

## 설치 파일 배포

`Chalkak.csproj`의 Version을 올린 뒤 GitHub Actions의 Windows installer를 실행하면 자체 포함 빌드와 MSI 설치·홈 화면 실행·제거 시험을 거쳐 MSI와 SHA-256 파일을 산출물로 남깁니다.
릴리스 저장소(`Itneun-Lab/chalkak`)에 해당 버전의 태그(예: `v1.3.1`)를 푸시하면 같은 시험을 마친 뒤 GitHub Releases에 게시합니다. 다른 저장소에서는 게시하지 않습니다.
Version에 `-rc.1` 같은 접미사를 붙이면 사전 릴리스로 게시되어 일반 사용자의 업데이트 대상에서 빠집니다. MSI 버전에는 숫자 부분만 쓰입니다.

## 개발 방식

이 프로젝트는 Anthropic의 AI 코딩 도우미 [Claude](https://www.anthropic.com/claude)(Claude Code)로 개발했습니다. 설계·구현·시험의 대부분을 Claude와 함께 진행했습니다.

</details>

[MIT License](LICENSE)를 따릅니다. 재배포할 때는 [NOTICE](NOTICE) 파일도 함께 포함해 주세요.

Copyright 2026 Itneun Lab
