/**
 * The few texts the main process shows itself: tray menu, tray balloon and file dialogs.
 * Everything else lives in the renderer (src/renderer/src/i18n).
 */
export interface MainTexts {
  trayIsolating: string // {game}
  trayNotIsolating: string
  trayOpen: string
  trayStop: string
  traySettings: string
  trayQuit: string
  balloonTitle: string
  balloonIsolating: string
  balloonIdle: string
  pickExeTitle: string
  pickExeFilter: string
  exportTitle: string
  exportFilter: string
  trayPlay: string
  trayNoProfiles: string
  notifyStartedTitle: string
  notifyStartedBody: string // {game}
  notifyEndedTitle: string
  notifyEndedBody: string // {game}
  notifyGameClosed: string // {game}
  notifyFailedTitle: string // {game}
  notifyFailedBody: string
  notifyNothingTitle: string
  notifyNothingBody: string
  notifyUpdateTitle: string // {version}
  notifyUpdateBody: string
  notifyReadyTitle: string // {version}
  notifyReadyBody: string
  riskTitle: string
  riskMessage: string // {game}
  riskAntiCheat: string // {name}
  riskDetail: string
  riskContinue: string
  riskCancel: string
  backupExportTitle: string
  backupOpenTitle: string
  backupFilter: string
  reportWhat: string
  reportExpected: string
  reportAttach: string // {file}
  overlayFps: string
  overlayFrame: string
  overlayLatency: string
  overlayScreen: string
  overlayMs: string // {value}
  overlayWorst: string // {value}
  overlayHz: string // {value}
  overlayMeasuring: string
  overlayNoRenderer: string
  overlayPressButton: string
  overlayNote: string
  noticeDisconnected: string // {n}
  noticeReconnected: string // {n}
  noticeLowBattery: string // {n}
}

const en: MainTexts = {
  trayIsolating: 'Isolating {game}',
  trayNotIsolating: 'Not isolating',
  trayOpen: 'Open InputSplit',
  trayStop: 'Stop isolation',
  traySettings: 'Settings',
  trayQuit: 'Quit InputSplit',
  balloonTitle: 'InputSplit is still running',
  balloonIsolating:
    'The game stays isolated. Use the tray icon to open InputSplit or stop isolation.',
  balloonIdle: 'InputSplit keeps running in the notification area.',
  pickExeTitle: 'Choose the game executable',
  pickExeFilter: 'Applications',
  exportTitle: 'Export diagnostics',
  exportFilter: 'Text',
  trayPlay: 'Play',
  trayNoProfiles: 'No profiles yet',
  notifyStartedTitle: 'Isolation is on',
  notifyStartedBody: '{game} keeps its controller. Your keyboard and mouse stay free.',
  notifyEndedTitle: 'Isolation ended',
  notifyEndedBody: '{game} is back to normal.',
  notifyGameClosed: '{game} was closed, so isolation ended.',
  notifyFailedTitle: 'Could not isolate {game}',
  notifyFailedBody: 'Open InputSplit to see why.',
  notifyNothingTitle: 'Nothing to start',
  notifyNothingBody: 'Start a game that has a profile, then use the controller shortcut again.',
  notifyUpdateTitle: 'InputSplit {version} is available',
  notifyUpdateBody: 'Open InputSplit to install it.',
  notifyReadyTitle: 'InputSplit {version} is ready',
  notifyReadyBody: 'It installs when you restart InputSplit. Click to open it.',
  riskTitle: 'Anti-cheat protection is off',
  riskMessage: '{game} is an online game or uses anti-cheat. Isolate it anyway?',
  riskAntiCheat: 'Detected anti-cheat: {name}.',
  riskDetail:
    'InputSplit loads its code into the game, the same way some cheats do. The game can ban your account for it, sometimes days later and permanently. Some anti-cheats also stop the game from starting or close it. Go ahead only if you accept that risk.',
  riskContinue: 'Isolate anyway',
  riskCancel: 'Cancel',
  backupExportTitle: 'Export profiles and settings',
  backupOpenTitle: 'Import profiles and settings',
  backupFilter: 'InputSplit backup',
  reportWhat: 'What happened?',
  reportExpected: 'What did you expect to happen?',
  reportAttach:
    'Please attach the report: drag {file} from the folder that just opened into this box.',
  overlayFps: 'FPS',
  overlayFrame: 'Frame',
  overlayLatency: 'Input → frame',
  overlayScreen: 'Screen',
  overlayMs: '{value} ms',
  overlayWorst: 'worst {value}',
  overlayHz: '{value} Hz',
  overlayMeasuring: 'Measuring…',
  overlayNoRenderer: 'Not available in this game',
  overlayPressButton: 'Press a button',
  overlayNote: 'PC only: controller, cable and TV delay not included',
  noticeDisconnected: 'Controller {n} disconnected',
  noticeReconnected: 'Controller {n} is back',
  noticeLowBattery: 'Controller {n}: battery is low',
}

export function mainTexts(_locale = 'en'): MainTexts {
  return en
}
