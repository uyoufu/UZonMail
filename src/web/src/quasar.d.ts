

import 'quasar';
import type { QVueGlobals } from 'quasar/dist/types/globals';

declare module 'vue' {
  interface ComponentCustomProperties {
    $q: QVueGlobals;
  }
}

declare module '@vue/runtime-core' {
  interface ComponentCustomProperties {
    $q: QVueGlobals;
  }
}
