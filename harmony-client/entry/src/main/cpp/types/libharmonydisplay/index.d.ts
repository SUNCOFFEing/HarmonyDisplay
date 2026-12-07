export const startStream: (host: string, port: number, surfaceId: string, clientName: string) => boolean;
export const stopStream: () => void;
export const requestKeyFrame: () => void;
export const getStatsJson: () => string;
export const startDiscovery: (port: number) => boolean;
export const stopDiscovery: () => void;
export const getDiscoveredHostsJson: () => string;
