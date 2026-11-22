declare namespace chrome {
  const webview: {
    hostObjects?: {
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
