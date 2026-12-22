; ============================================================
; 大文件夹（DesktopBigFolder）Inno Setup 安装脚本
; 编译器：Inno Setup 6.0.5（官方 Unicode 版本）
; 安装范围：Program Files + HKLM Shell 注册；安装器请求管理员权限
; 主程序：asInvoker 普通权限常驻（F1 硬要求）
; 输出：单个 .exe 安装包
; ============================================================

#define MyAppName "大文件夹"
#define MyAppVersion "1.20.1"
#define MyAppPublisher "DesktopBigFolder"
#define MyAppExeName "DesktopBigFolder.exe"
#define MyAppId "{{0AA9D7A7-2CA1-46A0-9D04-72020C9BBBD9}"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
; Inno 要求 VersionInfoVersion 是四段数字，缺一段会导致文件属性显示异常。
VersionInfoVersion={#MyAppVersion}.0
VersionInfoDescription={#MyAppName} 安装程序
VersionInfoCompany=DesktopBigFolder
VersionInfoProductName={#MyAppName}
VersionInfoCopyright=Copyright (C) 2026 DesktopBigFolder
; 声明支持的最低系统：低于此版本时系统会给出明确提示，而不是含糊的“无法运行”。
MinVersion=10.0.17763
; 防止用户连点两次安装包导致两个安装器同时写同一目录。
SetupMutex=DesktopBigFolderSetupMutex
; F1：安装到所有用户可读的 Program Files，避免提权后写入管理员账户的 LocalAppData。
DefaultDirName={autopf}\DesktopBigFolder
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
; F1：双击安装包由 UAC 自动申请管理员权限；主程序 manifest 仍是 asInvoker。
PrivilegesRequired=admin
; 覆盖安装时不要复用旧版的用户目录，统一升级到 Program Files；配置在 LocalAppData 中另行保留。
UsePreviousAppDir=no
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
OutputDir=..\dist
OutputBaseFilename=DesktopBigFolder-Setup-{#MyAppVersion}
SetupIconFile=..\src\DesktopBigFolder\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=no
; 关闭 Inno 自带的 Restart Manager 处理。
; 托盘常驻程序不响应 WM_CLOSE，RM 会判定“无法自动关闭所有应用程序”并弹框，
; 用户必须手动去托盘退出才能继续——这正是要消除的交互。
; 现在完全交给 [Code] 的 StopDesktopBigFolder：优雅退出 → 轮询 → 强杀 → 校验。
CloseApplications=no
RestartApplications=no
; Inno 6.0.5 在部分系统上无法直接读取中文文件名；package.ps1 会先生成 ASCII 临时副本。
InfoBeforeFile=install-notes.txt
AllowNoIcons=yes
DisableWelcomePage=no
DisableReadyPage=no
DisableFinishedPage=no
SetupLogging=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "startup"; Description: "开机时自动启动（推荐）"; GroupDescription: "附加任务："; Flags: checkedonce
; N5：默认勾选；取消后安装器不会创建公共桌面快捷方式。
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式："; Flags: checkedonce

[Files]
; restartreplace：万一旧进程无法结束（被杀软保护、句柄残留等极端情况），
; Inno 会把替换排到下次重启，安装本身照常完成，不会卡在“请先关闭程序”。
Source: "..\dist\publish\DesktopBigFolder.exe"; DestDir: "{app}"; Flags: ignoreversion restartreplace
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion isreadme
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
; F5：所有用户开始菜单，保证当前登录用户及新建用户都能搜索到。
Name: "{commonprograms}\{#MyAppName}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{commonprograms}\{#MyAppName}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
; N5：可选公共桌面快捷方式；卸载时由 Inno 自动清理。
Name: "{commondesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
; F1/F4：桌面右键菜单写到 HKLM，避免提权后 HKCU 指向管理员账户。
; ArchitecturesInstallIn64BitMode=x64 时 [Registry] 默认使用 64 位视图，
; 确保 64 位资源管理器读取同一项；卸载时删除整个键。
Root: HKLM; Subkey: "Software\Classes\DesktopBackground\Shell\DesktopBigFolder"; ValueType: string; ValueName: "MUIVerb"; ValueData: "新建大文件夹"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\DesktopBackground\Shell\DesktopBigFolder"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#MyAppExeName}"",0"
Root: HKLM; Subkey: "Software\Classes\DesktopBackground\Shell\DesktopBigFolder"; ValueType: string; ValueName: "Position"; ValueData: "Top"
Root: HKLM; Subkey: "Software\Classes\DesktopBackground\Shell\DesktopBigFolder\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" --new-folder-at-cursor"; Flags: uninsdeletekey

[Run]
; F1/F4：安装器已提权，但这两条以“原登录用户”执行：
; 1) 写原用户 HKCU Run（不会写进管理员账户）；
; 2) 启动主程序时也是普通权限（Medium 完整性），不会造成 UIPI 拖放阻断。
;
; v1.5.0 备注：某些环境下 runasoriginaluser 拿不到非提权令牌（同用户 UAC 提升、
; 或内置管理员账户），主程序会自己检测提权并通过资源管理器以普通权限重启一次。
; 该重启命令**只能**给 explorer.exe 传 exe 路径本身——多传开关会让 explorer 解析失败，
; 退回打开“文档”文件夹（v1.4.1 及更早版本的实际表现）。主程序内已修正，安装器无需改动。
Filename: "{app}\{#MyAppExeName}"; Parameters: "--register-startup={code:StartupFlag}"; WorkingDir: "{app}"; Flags: runhidden runasoriginaluser; Check: CanLaunchAfterInstall
Filename: "{app}\{#MyAppExeName}"; Description: "启动 {#MyAppName}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent runasoriginaluser; Check: CanLaunchAfterInstall

[UninstallRun]
; 兜底：即使 CurUninstallStepChanged 里的 StopDesktopBigFolder 因异常未执行，
; 这里再请求一次干净退出；进程已结束时主程序会走快速路径立即返回。
Filename: "{app}\{#MyAppExeName}"; Parameters: "--shutdown"; Flags: runhidden waituntilterminated; RunOnceId: "StopDesktopBigFolder"
; 二次兜底：把保管库中残留的条目移回桌面，避免随数据目录一起被删除。
Filename: "{app}\{#MyAppExeName}"; Parameters: "--restore-vault"; Flags: runhidden waituntilterminated; RunOnceId: "RestoreVaultOnUninstall"

[UninstallDelete]
; 删除安装目录下可能由运行期生成的文件；用户配置在 CurUninstallStepChanged 中按原用户清理。
Type: filesandordirs; Name: "{app}\logs"
Type: filesandordirs; Name: "{app}\icon-cache"

[Code]
var
  // 旧进程没能被结束：本次安装把文件替换排到了重启，完成页不能再启动旧程序。
  GStopFailed: Boolean;

// 判断“大文件夹”主程序是否仍在运行。
// 只按镜像名匹配；本产品进程名固定，不会误伤其它程序。
function IsAppRunning(): Boolean;
var
  ResultCode: Integer;
begin
  Result := False;
  if Exec(ExpandConstant('{sys}\cmd.exe'),
    '/c tasklist /FI "IMAGENAME eq DesktopBigFolder.exe" | find /I "DesktopBigFolder.exe" >nul',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Result := (ResultCode = 0);
end;

// 结束所有“大文件夹”进程，供安装覆盖前与卸载删除前调用。
// 顺序：① 用已安装版本自己的 --shutdown 请求优雅退出（还原保管库、注销托盘图标、
//          等其它实例清干净），这一步最干净，正常情况下走到这里就够了；
//       ② 最多等 8 秒（16 × 500ms）；
//       ③ 仍有残留才 taskkill /F /T 强制结束（/T 一并结束其子进程，
//          包括提权重启期间的中间进程）；
//       ④ 强制结束后再等 2 秒确认进程表真的干净了才返回。
// 返回 True 表示最终确认没有残留进程。
function StopDesktopBigFolder(const AppDir: String): Boolean;
var
  ResultCode, Attempts: Integer;
  ShutdownExe: String;
begin
  if not IsAppRunning() then
  begin
    Result := True;
    exit;
  end;

  // 旧版本可能不认识 --shutdown（或该参数曾只发 IPC 不等待），
  // 因此这里不依赖它的退出码，只借它触发一次尽量干净的退出。
  // 注意：{app} 在安装阶段指向“本次安装目录”，升级场景下就是旧版所在目录；
  // 如果用户之前是便携版（装在别处），这条会静默跳过，由下面的强杀兜底。
  ShutdownExe := AppDir + '\DesktopBigFolder.exe';
  if FileExists(ShutdownExe) then
    Exec(ShutdownExe, '--shutdown', AppDir, SW_HIDE, ewWaitUntilTerminated, ResultCode);

  Attempts := 0;
  while (Attempts < 16) and IsAppRunning() do
  begin
    Sleep(500);
    Attempts := Attempts + 1;
  end;

  if IsAppRunning() then
  begin
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /T /IM DesktopBigFolder.exe',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    // 强杀是异步的：句柄与镜像映射释放需要一点时间，立刻复制文件仍会报“正在使用”。
    Sleep(1200);
  end;

  Result := not IsAppRunning();
end;

// 安装/覆盖安装：在复制文件之前结束旧进程。
// 这里**不再**因为“杀不掉”而中止安装——那等于强迫用户先去托盘手动退出，
// 正是本次要消除的交互。杀不掉时交给 [Files] 的 restartreplace：
// Inno 把替换排到下次重启，安装照常完成，只是新版本要重启后才生效。
// 返回非空字符串 = 中止安装并显示该消息（仅在用户明确选择取消时）。
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  GStopFailed := False;

  if StopDesktopBigFolder(ExpandConstant('{app}')) then
    exit;

  GStopFailed := True;
  // 失败也继续，但要让用户知道“装完要重启才生效”，并给一次反悔机会。
  // 静默安装没有交互界面，默认继续（默认按钮 = 是）。
  if SuppressibleMsgBox('未能自动结束正在运行的“大文件夹”。' + #13#10 + #13#10 +
      '安装仍会继续，但新版本要等到下次重启后才会生效。是否继续安装？',
      mbConfirmation, MB_YESNO, IDYES) = IDNO then
  begin
    Result := '安装已取消：正在运行的“大文件夹”未能被自动结束。' + #13#10 +
              '请从任务栏托盘图标右键选择“退出”，然后重新运行安装包。';
  end;
end;

// 结束失败时不要启动程序：那时 {app}\DesktopBigFolder.exe 还是旧版本，
// 启动它就等于把旧版又拉起来一次。
function CanLaunchAfterInstall(): Boolean;
begin
  Result := not GStopFailed;
end;

// F1/N5：把安装向导里的“开机启动”任务转换为原用户 Run 的写入/删除参数。
function StartupFlag(Param: String): String;
begin
  if WizardIsTaskSelected('startup') then
    Result := '1'
  else
    Result := '0';
end;

// 覆盖安装兼容：旧版（1.0.x）把程序/快捷方式写在当前用户目录。
// 安装器提权后 GetEnv 仍来自原登录用户环境；只删除本产品固定路径，避免误删。
procedure CleanupLegacyCurrentUser();
var
  LocalAppData, AppData, UserProfile: String;
  OldInstall, OldStartMenu, NewInstall: String;
begin
  LocalAppData := GetEnv('LOCALAPPDATA');
  AppData := GetEnv('APPDATA');
  UserProfile := GetEnv('USERPROFILE');
  NewInstall := ExpandConstant('{app}');

  if LocalAppData <> '' then
  begin
    OldInstall := LocalAppData + '\Programs\DesktopBigFolder';
    if (CompareText(OldInstall, NewInstall) <> 0) and DirExists(OldInstall) then
      DelTree(OldInstall, True, True, True);
  end;

  if AppData <> '' then
  begin
    OldStartMenu := AppData + '\Microsoft\Windows\Start Menu\Programs\大文件夹';
    if DirExists(OldStartMenu) then
      DelTree(OldStartMenu, True, True, True);
  end;

  if UserProfile <> '' then
  begin
    // 旧版/其他安装方式可能留下的桌面快捷方式；新版的公共桌面项由 [Icons] 管理。
    DeleteFile(UserProfile + '\Desktop\大文件夹.lnk');
  end;
end;

// v4 保管库安全兜底：卸载前必须把 Vault 里“被收纳的真实文件”移回该用户桌面。
// 否则后面的 DelTree(DataDir) 会把用户文件一并删掉——这是本版本最重要的一条卸载约束。
// 只做移动，不做删除；目标重名时自动追加 “ (2)”“ (3)”；只在目录已空时才删目录。
function IsDirectoryEmpty(const Dir: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := True;
  if not FindFirst(Dir + '\*', FindRec) then exit;
  try
    repeat
      if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
      begin
        Result := False;
        Break;
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

procedure ReclaimVault(const ProfilePath: String);
var
  VaultRoot, DesktopDir, EntryName, Target, Base, Ext: String;
  FolderRec, EntryRec: TFindRec;
  Index: Integer;
begin
  VaultRoot := ProfilePath + '\AppData\Local\DesktopBigFolder\Vault';
  if not DirExists(VaultRoot) then exit;

  DesktopDir := ProfilePath + '\Desktop';
  if not DirExists(DesktopDir) then ForceDirectories(DesktopDir);

  if FindFirst(VaultRoot + '\*', FolderRec) then
  try
    repeat
      // 用 DirExists 判断是否为目录，避免依赖 TFindRec 字段名在不同 Inno 版本中的差异。
      if (FolderRec.Name <> '.') and (FolderRec.Name <> '..') and
         DirExists(VaultRoot + '\' + FolderRec.Name) then
      begin
        if FindFirst(VaultRoot + '\' + FolderRec.Name + '\*', EntryRec) then
        try
          repeat
            if (EntryRec.Name = '.') or (EntryRec.Name = '..') then Continue;
            EntryName := VaultRoot + '\' + FolderRec.Name + '\' + EntryRec.Name;
            Base := ChangeFileExt(EntryRec.Name, '');
            Ext := ExtractFileExt(EntryRec.Name);
            Target := DesktopDir + '\' + EntryRec.Name;
            Index := 2;
            while FileExists(Target) or DirExists(Target) do
            begin
              Target := DesktopDir + '\' + Base + ' (' + IntToStr(Index) + ')' + Ext;
              Index := Index + 1;
            end;
            RenameFile(EntryName, Target);
          until not FindNext(EntryRec);
        finally
          FindClose(EntryRec);
        end;
      end;
    until not FindNext(FolderRec);
  finally
    FindClose(FolderRec);
  end;

  // 逐层清理已空的视图目录；仍有内容的目录保留，绝不删用户数据。
  if FindFirst(VaultRoot + '\*', FolderRec) then
  try
    repeat
      if (FolderRec.Name <> '.') and (FolderRec.Name <> '..') and
         DirExists(VaultRoot + '\' + FolderRec.Name) and
         IsDirectoryEmpty(VaultRoot + '\' + FolderRec.Name) then
        RemoveDir(VaultRoot + '\' + FolderRec.Name);
    until not FindNext(FolderRec);
  finally
    FindClose(FolderRec);
  end;
  if IsDirectoryEmpty(VaultRoot) then RemoveDir(VaultRoot);
end;

// 卸载时清理某个 HKU SID 下的当前用户注册项与配置目录。
procedure CleanupUserHive(const Sid: String);
var
  RunKey, ShellKey, ProfilePath, DataDir, OldInstall, StartMenu: String;
begin
  RunKey := Sid + '\Software\Microsoft\Windows\CurrentVersion\Run';
  ShellKey := Sid + '\Software\Classes\DesktopBackground\Shell\DesktopBigFolder';
  RegDeleteValue(HKEY_USERS, RunKey, 'DesktopBigFolder');
  RegDeleteKeyIncludingSubkeys(HKEY_USERS, ShellKey);

  if RegQueryStringValue(HKEY_LOCAL_MACHINE,
       'Software\Microsoft\Windows NT\CurrentVersion\ProfileList\' + Sid,
       'ProfileImagePath', ProfilePath) and (ProfilePath <> '') then
  begin
    DataDir := ProfilePath + '\AppData\Local\DesktopBigFolder';
    OldInstall := ProfilePath + '\AppData\Local\Programs\DesktopBigFolder';
    StartMenu := ProfilePath + '\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\大文件夹';
    // 先还原保管库，再删数据目录。
    ReclaimVault(ProfilePath);
    if DirExists(DataDir) then DelTree(DataDir, True, True, True);
    if DirExists(OldInstall) then DelTree(OldInstall, True, True, True);
    if DirExists(StartMenu) then DelTree(StartMenu, True, True, True);
    DeleteFile(ProfilePath + '\Desktop\大文件夹.lnk');
  end;
end;

// D4/G2：提权卸载时当前 HKCU 是管理员账户，必须遍历已加载的用户 hive，
// 才能清掉原登录用户的右键菜单、Run 项、配置目录和旧快捷方式。
procedure CleanupAllUserHives();
var
  Names: TArrayOfString;
  I: Integer;
begin
  if RegGetSubkeyNames(HKEY_USERS, '', Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      // 系统内置 hive 不处理；只处理真实用户 SID（含 S-1-5-21 或已加载的本地账户）。
      if (Names[I] = '.DEFAULT') or (Names[I] = 'S-1-5-18') or
         (Names[I] = 'S-1-5-19') or (Names[I] = 'S-1-5-20') or
         (Pos('_Classes', Names[I]) > 0) then
        Continue;
      CleanupUserHive(Names[I]);
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    CleanupLegacyCurrentUser();
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    // 顺序关键（缺陷修复）：结束进程 → 还原保管库 → 删除数据目录。
    // usUninstall 早于 [UninstallRun] 与文件删除，若此处不结束进程，
    // 旧进程仍持有保管库文件，ReclaimVault 的 RenameFile 会失败，
    // 文件随后被 DelTree 一并删除 = 用户桌面文件丢失。
    if not StopDesktopBigFolder(ExpandConstant('{app}')) then
    begin
      MsgBox('无法结束正在运行的“大文件夹”进程，卸载已中止。' + #13#10 + #13#10 +
             '原因：进程可能正被占用或无响应。继续卸载会删掉仍存放在保管库中的桌面文件。' + #13#10 +
             '请从任务栏托盘图标右键选择“退出”，或结束任务管理器中的 DesktopBigFolder.exe 后重试。',
             mbError, MB_OK);
      Abort;
    end;

    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'DesktopBigFolder');
    RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, 'Software\Classes\DesktopBackground\Shell\DesktopBigFolder');

    // 注意：提权上下文里的 {localappdata}/USERPROFILE 可能指向管理员账户，
    // 不能用来定位“原登录用户”的配置与保管库。原用户的还原与清理统一交给
    // CleanupAllUserHives 按 ProfileList 的 SID 处理，避免把文件错移到管理员桌面。
    CleanupAllUserHives();

    // HKLM 项由 [Registry] 的 uninsdeletekey 删除；这里再做一次兜底（32 位视图）。
    RegDeleteKeyIncludingSubkeys(HKEY_LOCAL_MACHINE, 'Software\Classes\DesktopBackground\Shell\DesktopBigFolder');
  end;
end;
