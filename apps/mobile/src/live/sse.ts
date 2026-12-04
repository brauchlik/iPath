// Server-sent events read from a byte stream (EventSource cannot send the Authorization header, so the app reads the stream with fetch).
// The wire format: lines "field: value", a blank line ends an event, lines starting with ":" are comments (the heartbeat).
export interface SseEvent {
  type: string;
  data: string;
}

export function createSseParser(onEvent: (event: SseEvent) => void) {
  let buffer = '';
  let type = '';
  let data: string[] = [];

  function line(text: string) {
    if (text === '') {
      if (data.length > 0) onEvent({ type: type || 'message', data: data.join('\n') });
      type = '';
      data = [];
      return;
    }

    if (text.startsWith(':')) return;
    const colon = text.indexOf(':');
    const field = colon < 0 ? text : text.slice(0, colon);
    let value = colon < 0 ? '' : text.slice(colon + 1);
    if (value.startsWith(' ')) value = value.slice(1);
    if (field === 'event') type = value;
    else if (field === 'data') data.push(value);
  }

  return {
    push(chunk: string) {
      buffer += chunk;
      const terminator = /\r\n|\n|\r/;
      let match = terminator.exec(buffer);
      while (match !== null) {
        // A lone "\r" at the very end may be the first half of "\r\n": wait for the next chunk.
        if (match[0] === '\r' && match.index === buffer.length - 1) return;
        line(buffer.slice(0, match.index));
        buffer = buffer.slice(match.index + match[0].length);
        match = terminator.exec(buffer);
      }
    },
  };
}
