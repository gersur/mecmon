export function getOrigin() {
  return globalThis.location.origin;
}

export function getToken() {
  try {
    return new URLSearchParams(globalThis.location.search).get("token") ?? "";
  } catch {
    return "";
  }
}
