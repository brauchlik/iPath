import { computed } from 'vue';
import { useSystemStatus } from './useSystemStatus';

// ENV1: "<environment name> · v<version>", or '' when the installation sets no name (nothing is shown then, so an installation without one looks as
// before). The name is the installation's own App:EnvironmentName from the anonymous system status, plain text. The version is the server's, or
// the one this page was built with while the server has not answered.
export function useEnvText() {
  const status = useSystemStatus();
  return computed(() => {
    const name = status.value.environmentName?.trim();
    if (!name) return '';
    const version = status.value.version?.trim() || __APP_VERSION__;
    return version ? `${name} · v${version}` : name;
  });
}
