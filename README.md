# Minecraft GyuminServer NeoForge Modpack Auto Installer

> **Minecraft 1.21.1 GyuminServer NeoForge Modpack Auto Installer**
> 
> 마인크래프트 규민 서버 플레이를 위한 필수 모드, Java 21, NeoForge 모더 및 게임 디렉터리 설정을 한 번에 자동으로 진행해주는 C# 콘솔 프로그램입니다.

---

## 🇰🇷 한국어 (Korean)

### 📌 프로젝트 개요 (Overview)
이 프로젝트는 **마인크래프트 1.21.1 규민 서버** 접속에 필요한 필수 환경(Java 21, NeoForge, 서버 모드 패크)을 사용자가 번거롭게 하나씩 설치할 필요 없이, 단 한 번의 실행으로 자동화해주는 윈도우용 CLI 툴입니다.

원격 `modpack.json` 서버 설정을 읽어와 최신 모드 목록을 유지하며, 구버전 모드 자동 정리가 이루어집니다.

---

### ✨ 주요 기능 (Features)
1. **사전 환경 및 연결 검사**
   - 인터넷 연결 상태 검사 (`Ping 8.8.8.8`)
   - 마인크래프트 런처 및 프로세스 중복 실행 여부 감지
   - `.minecraft` 기본 폴더 존재 여부 확인
2. **Java 21 자동 검사 및 설치**
   - 시스템에 Java가 설치되어 있는지 확인 후, 부재 시 Oracle JDK 21 설치 프로그램을 자동 다운로드 및 관리자 권한(`UAC`) 실행
3. **NeoForge 1.21.1 모더 자동 다운로드 및 설치**
   - NeoForge 환경이 감지되지 않으면 인스톨러 JAR를 다운로드하여 클라이언트 설치 진행
4. **게임 디렉터리 분리 및 설정 자동 연동**
   - `.minecraft/_neoforge_1.21.1` 별도 게임 경로 자동 생성
   - 기존 `options.txt` 설정값을 복사하여 사용자 그래픽/조작 설정 유지
   - `launcher_profiles.json`을 수정하여 마인크래프트 런처에 해당 디렉터리 자동 지정
5. **스마트 모드 패크 동기화**
   - `modpack.json` 원격 서버 목록 수신
   - 프로그레스 바(Progress Bar)를 통한 실시간 다운로드 용량 및 진행률 표시
   - **구버전 및 삭제된 모드 자동 정리**: 서버 목록에 없는 기존 `.jar` 모드 자동 삭제
   - 최신 모드만 선별하여 다운로드 (중복 다운로드 방지)

---

### 🚀 사용 방법 (Usage)
1. **사전 준비**
   - 마인크래프트 공식 런처를 실행하여 **Minecraft 1.21.1** 바닐라 버전을 최소 1회 실행 후 종료합니다.
2. **설치기 실행**
   - 빌드된 `.exe` 실행 파일을 다운로드하여 실행합니다.
   - Java가 설치되지 않은 경우, 자동 다운로드 후 뜨는 Java 설치 창을 진행하고 안내에 따라 프로그램 재실행을 진행합니다.
3. **설치 완료 후**
   - 모든 과정이 완료되면 마인크래프트 기본 런처를 엽니다.
   - 프로필 선택란에서 **NeoForge** 프로필을 선택 후 플레이를 눌러 서버에 접속합니다.

---

### 🛠 기술 스택 및 요구 사항 (Tech Stack & Requirements)
- **Language**: C# (.NET Framework / .NET Console)
- **Target OS**: Windows 10/11 (x64)
- **Target Game Version**: Minecraft 1.21.1 (NeoForge)

---

## 🇺🇸 English

### 📌 Overview
This repository provides an automated C# console installer for **Minecraft 1.21.1 Gyumin Server**. It handles everything required to play on the server—including Java 21, NeoForge mod loader, dedicated game directory linkage, and remote modpack synchronization—with a single execution.

---

### ✨ Features
1. **Pre-flight System Checks**
   - Verifies active internet connectivity via Google Ping test.
   - Detects running Minecraft/Java processes to prevent file lock errors.
   - Ensures the base `.minecraft` directory exists.
2. **Automated Java 21 Setup**
   - Checks local system for Java runtime; downloads Oracle JDK 21 installer and prompts with elevated UAC permissions if missing.
3. **NeoForge 1.21.1 Loader Installation**
   - Detects if NeoForge installer is needed and runs `--installClient` automatically.
4. **Dedicated Game Directory Configuration**
   - Isolates server files into `.minecraft/_neoforge_1.21.1`.
   - Automatically migrates existing `options.txt` to keep keybinds and display options intact.
   - Updates `launcher_profiles.json` to assign the isolated game directory directly to official Minecraft launcher profiles.
5. **Smart Modpack Synchronization**
   - Fetches configuration from remote `modpack.json`.
   - Real-time download progress bar displaying speed, percentage, and MBs.
   - **Legacy Cleanup**: Automatically detects and deletes outdated/removed `.jar` files in local mods directory.
   - Downloads missing or updated mods efficiently.

---

### 🚀 How to Use
1. **Prerequisites**
   - Open official Minecraft Launcher and run **Minecraft 1.21.1** (Vanilla) at least once.
2. **Run Installer**
   - Download and run the compiled `.exe` file.
   - If prompted for Java 21 installation, complete the setup wizard and rerun the installer.
3. **Play**
   - Once completed, launch the official Minecraft Launcher.
   - Select the **NeoForge 1.21.1** profile and hit **Play**.

---

### 🛠 Tech Stack & Requirements
- **Language**: C#
- **Target OS**: Windows 10/11 (x64)
- **Target Game Version**: Minecraft 1.21.1 (NeoForge)
