<p align="center">
  <img src="src/DdoddoZip.App/Assets/app-source.png" width="112" alt="또또집 아이콘">
</p>

<h1 align="center">또또집 (DdoddoZip)</h1>

<p align="center">광고 없는 가벼운 Windows 압축 프로그램이에요.</p>

<p align="center">압축하고 푸는 데 필요한 기능만 담았어요. 한글 파일명이 깨지지 않게 처리하고, 탐색기 우클릭으로 바로 압축하고 풀 수 있어요.</p>

<p align="center">화면 언어: 한국어 · English · 简体中文 · Español · 日本語 (설정에서 변경)</p>

<p align="center">
  <a href="../../releases/latest"><b>설치 파일 내려받기</b></a> ·
  Windows 10/11 64비트 · 무료 · MIT 라이선스
</p>

<p align="center">
  <img src="docs/screenshot.png" width="720" alt="또또집에서 ZIP 파일을 연 화면">
</p>

<p align="center"><a href="#english">English</a></p>

---

## 특징

- **광고·번들 설치 없음.** 설치 파일 하나면 끝이에요.
- **한글 파일명 자동 처리.** 다른 곳에서 열어도 이름이 깨질 걱정을 줄여요. 옛 윈도우(CP949)나 맥에서 만든 ZIP도 자동으로 맞추고, 필요하면 직접 바꿀 수도 있어요.
- **탐색기 우클릭 메뉴.** 파일이나 폴더를 우클릭하면 6가지 메뉴로 바로 압축하고 풀어요. "○○.zip으로 압축", "여기에 풀기", "○○\ 에 풀기" 등이 "더 많은 옵션 표시"에 나오고, 설정에서 켜고 끌 수 있어요.
- **검색과 미리보기.** 압축을 풀기 전에 안에서 검색하고(Ctrl+F) 그림·글 파일 내용을 미리 봐요. 모든 폴더를 한 번에 찾고 `*.pdf`처럼 확장자로도 찾을 수 있으며, 결과에서 바로 골라 풀 수 있어요. (v1.7.0)
- **여러 압축 파일 한 번에 풀기.** 압축 파일 여러 개를 창에 끌어다 놓거나 탐색기에서 함께 골라 풀면 차례로 풀어요. 나뉜 조각은 하나로 묶어 다루고, 하나가 실패해도 나머지를 계속 푼 뒤 결과를 알려 줘요. (v1.7.0)
- **안전한 풀기.** 압축 파일 밖으로 파일을 쓰려는 공격(Zip Slip), 윈도우 예약 이름, 260자 넘는 긴 경로를 처리해요.
- **암호 압축.** 중요한 파일은 AES-256 암호를 걸어 압축해요. 7Z는 파일 이름까지 숨길 수 있어요.
- **무결성 검사.** 풀지 않고 파일이 손상되지 않았는지 확인해요.
- **다양한 형식.** 압축은 ZIP·7Z·TAR로 만들고, 풀기는 RAR·ISO·CAB 등 여러 형식을 지원해요.
- **빠름.** 작은 파일이 많은 압축 파일도 여러 파일을 동시에 써서 빠르게 풀어요.
- **분할 압축 안내.** `.z01`·`.001`처럼 나뉜 압축 파일에서 빠진 조각이 있으면 몇 번 조각이 없는지 알려 줘요. (v1.4.0)
- **암호 바로 재입력.** 암호를 잘못 넣으면 같은 창에서 오류를 알려 주고 바로 다시 입력할 수 있어요. (v1.4.0)
- **남은 시간 표시.** 용량이 큰 압축·풀기 작업은 남은 예상 시간(ETA)을 보여 줘요. (v1.4.0)
- **폴더 트리 끌어 풀기.** 왼쪽 폴더 트리의 폴더를 탐색기나 바탕화면으로 끌어다 놓으면 그 폴더만 바로 풀려요. 툴바의 "폴더 트리" 버튼으로 트리를 숨기거나 다시 보이게 할 수 있고, 다음에 켜도 그대로 유지돼요. (v1.5.0)
- **해시 확인.** 파일 목록에서 파일을 우클릭해 "해시 확인"을 고르면 압축을 풀지 않고도 SHA-256·MD5 값을 계산해 복사할 수 있어요. 받아 둔 해시 값을 붙여 넣으면 같은지 바로 알려 줘요. (v1.5.0)
- **분할 압축.** 압축할 때 10 MB·25 MB·100 MB·700 MB·4 GB 또는 원하는 크기(MB)를 골라 `사진.zip.001`, `.002`처럼 나눠 만들 수 있어요. 조각을 모두 한 폴더에 두고 `.001` 파일을 열면 그대로 풀려요. (v1.6.0)
- **나뉜 ZIP·RAR 풀기.** `.z01`+`.zip`은 `.zip` 파일을, `.part1.rar` 묶음은 `.part1.rar` 파일을 열면 나머지 조각을 이어 읽어 목록을 보고 풀 수 있어요. (v1.6.2)

## 지원 형식

| 형식 | 압축 | 풀기 |
|---|:---:|:---:|
| ZIP, 7Z, TAR, TAR.GZ, TAR.XZ, TAR.BZ2 | ✓ | ✓ |
| RAR, ISO, CAB, WIM, LZH, ARJ 등 | | ✓ |

## 설치

[Releases](../../releases/latest)에서 `DdoddoZip-<버전>-setup.exe`를 받아 실행해요.

- 관리자 권한이 필요해요 (우클릭 메뉴를 모든 사용자에게 등록하기 위해서예요).
- .NET 런타임이 들어 있어서 따로 설치할 것이 없어요.
- 아직 코드 서명 인증서가 없어서, 처음 실행할 때 "Windows의 PC 보호" 창이 뜰 수 있어요. **추가 정보 → 실행**을 눌러 주세요. 소스 코드가 공개돼 있어 어떤 프로그램인지 직접 확인할 수도 있어요.
- 압축 파일을 더블클릭으로 또또집에서 열려면: 압축 파일 우클릭 → 연결 프로그램 → 다른 앱 선택 → 또또집 → 항상.

## 명령줄 도구

설치 폴더의 `ddz.exe`로 같은 기능을 쓸 수 있어요.

```
ddz l 사진.zip                    목록 보기
ddz x 사진.zip -o D:\풀위치        풀기
ddz t 사진.zip                    검사
ddz a 새파일.7z 폴더 -p 암호       압축하기
```

## 빌드

필요: Windows 10/11 x64, .NET 10 SDK

```
dotnet build
dotnet test
```

빌드 결과물은 `%LOCALAPPDATA%\DdoddoZip.build`에 생겨요.

우클릭 메뉴 DLL과 설치 파일까지 만들려면 (Visual Studio C++ 도구, Inno Setup 6 필요):

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Test -Installer
```

## 구조

| 폴더 | 내용 |
|---|---|
| `src/DdoddoZip.Core` | 압축 엔진(7z.dll) 연결과 핵심 기능 |
| `src/DdoddoZip.App` | 화면 (WPF) |
| `src/DdoddoZip.ShellExt` | 탐색기 우클릭 메뉴 (C++) |
| `src/DdoddoZip.Cli` | 명령줄 도구 `ddz` |
| `tests/DdoddoZip.Tests` | 자동 테스트 |
| `installer` | 설치 파일 스크립트 (Inno Setup) |
| `docs` | 기획서부터 검수까지 단계별 개발 문서 |

## 라이선스

- 또또집 코드: MIT ([LICENSE.txt](LICENSE.txt))
- 압축 엔진: [7-Zip](https://7-zip.org) 26.06, Copyright (C) Igor Pavlov. GNU LGPL 2.1 + unRAR 조건.
  `third_party/7zip/7z.dll`은 공식 배포본을 수정하지 않고 사용하고, 라이선스 전문은 `third_party/7zip/License.txt`에 있어요. 고지는 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)에 있어요.
  unRAR 조건에 따라 또또집은 RAR 압축 기능을 만들지 않아요.

## English

DdoddoZip is a free, ad-free file archiver for Windows 10/11 (64-bit). Its interface is available in Korean, English, Simplified Chinese, Spanish, and Japanese. Open **Settings → Language** to change it; the change applies immediately. **Automatic (system language)** follows the Windows display language when supported and uses English otherwise.

- Creates ZIP, 7Z and TAR archives; extracts RAR, ISO, CAB, WIM and more.
- Fixes garbled Korean file names in ZIP files made on older Windows or macOS.
- Compress and extract from the Explorer right-click menu.
- AES-256 encryption for ZIP and 7Z, integrity test, and the `ddz` command-line tool.
- New in v1.7.0: search every folder inside an archive with Ctrl+F (part of a name, or `*.pdf`) and extract straight from the results; drop several archives at once to extract them one after another, with split pieces counted as one and a summary of any that failed.
- New in v1.6.2: open and extract split ZIP (`.z01` + `.zip`, open the `.zip`) and split RAR (`.part1.rar`, `.part2.rar`, ..., open part 1).
- New in v1.6.0: split a new archive into volumes (10 MB, 25 MB, 100 MB, 700 MB, 4 GB or your own size in MB), such as `photos.zip.001`, `.002`. Keep all pieces in one folder and open the `.001` file to extract.
- New in v1.5.0: drag a folder from the left folder tree straight into Explorer to extract just that folder, show or hide the tree from the toolbar, and check SHA-256 / MD5 of a file inside an archive (right-click, copy, or paste a hash to compare).
- New in v1.4.0: a clear message naming the missing part of a split archive (`.z01`, `.001`, ...), retry a wrong password right in the dialog, and an estimated time remaining (ETA) for large jobs.

Download the installer from [Releases](../../releases/latest).
