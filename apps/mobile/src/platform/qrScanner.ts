import jsQR from 'jsqr';
import { ScanError, type QrScanner } from './types';

export interface ScannerDeps {
  getUserMedia: (constraints: MediaStreamConstraints) => Promise<MediaStream>;
  decode: (data: Uint8ClampedArray, width: number, height: number) => string | null;
  schedule: (frame: () => void) => () => void;
  canvas: () => { getContext: (type: '2d', options?: object) => CanvasRenderingContext2D | null; width: number; height: number };
}

const scanEveryMs = 120;

function browserDeps(): ScannerDeps {
  return {
    getUserMedia: (constraints) => navigator.mediaDevices.getUserMedia(constraints),
    decode: (data, width, height) => jsQR(data, width, height, { inversionAttempts: 'dontInvert' })?.data ?? null,
    schedule: (frame) => {
      const timer = setTimeout(frame, scanEveryMs);
      return () => clearTimeout(timer);
    },
    canvas: () => document.createElement('canvas'),
  };
}

// A camera preview in a <video> and a JavaScript QR decoder (jsQR, Apache-2.0) on the frames: the same code on every platform.
export function createQrScanner(deps: () => ScannerDeps = browserDeps): QrScanner {
  return {
    async start(video, onText) {
      const d = deps();
      let stream: MediaStream;
      try {
        stream = await d.getUserMedia({ video: { facingMode: { ideal: 'environment' } }, audio: false });
      } catch (error) {
        const name = (error as { name?: string } | null)?.name;
        throw new ScanError(name === 'NotAllowedError' || name === 'SecurityError' ? 'denied' : 'unavailable');
      }

      video.srcObject = stream;
      video.setAttribute('playsinline', 'true');
      try {
        await video.play();
      } catch {
        // A hidden or interrupted preview: the frames below simply find nothing.
      }

      let stopped = false;
      let cancel: () => void = () => {};
      const canvas = d.canvas();
      const context = canvas.getContext('2d', { willReadFrequently: true });
      const tick = () => {
        if (stopped) return;
        if (context && video.videoWidth > 0) {
          canvas.width = video.videoWidth;
          canvas.height = video.videoHeight;
          context.drawImage(video, 0, 0, canvas.width, canvas.height);
          const image = context.getImageData(0, 0, canvas.width, canvas.height);
          const text = d.decode(image.data, image.width, image.height);
          if (text) {
            onText(text);
            return;
          }
        }

        cancel = d.schedule(tick);
      };
      cancel = d.schedule(tick);

      return {
        stop() {
          stopped = true;
          cancel();
          for (const track of stream.getTracks()) track.stop();
          video.srcObject = null;
        },
      };
    },
  };
}
