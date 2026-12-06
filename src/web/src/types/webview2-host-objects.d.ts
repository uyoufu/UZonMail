declare namespace chrome {
  const webview: {
    addEventListener(type: 'message', listener: (event: MessageEvent<unknown>) => void): void
    removeEventListener(type: 'message', listener: (event: MessageEvent<unknown>) => void): void
    hostObjects?: {
      uzonMailNotification?: {
        Show(id: string, title: string, body: string, target: string, userId: string): Promise<boolean>
      }
      sync?: {
        uzonMailLocale?: {
          GetCurrentLocale: () => string
        }
      }
      uzonMailUpdater?: {
        BeginUpdate: () => Promise<boolean>
      }
      uzonMailLocale?: {
        SetCurrentLocale: (locale: string) => Promise<boolean>
      }
    }
  } | undefined
}

interface Window {
  chrome?: typeof chrome
}
