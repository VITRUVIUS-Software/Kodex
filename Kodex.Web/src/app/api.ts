import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom, map, of, switchMap } from 'rxjs';

// Shapes of docs/API.md, one interface per object. That file is the contract.

export type Visibility = 'private' | 'organization' | 'people' | 'everyone';
export type DocumentStatus = 'indexed' | 'scan' | 'unsupported' | 'missing';

/** `cloudFragments`: Kaska Studio may send fragments of the documents to cloud AI models; the web itself does not use it. */
export interface Info { name: string; version: string; documents: number; anonymousRead: boolean; sso: boolean; webSignIn: boolean; cloudFragments: boolean }
/** `organizations`: where the person works; absent or null = the whole instance is one organization. */
export interface Me { id: string; name: string; admin: boolean; organizations?: { id: string; name: string }[] | null }
export interface PersonRef { id: string; name: string }

/** Whether a norm is in force; set by an administrator, a replaced or withdrawn one is still found. */
export type Validity = 'in-force' | 'replaced' | 'withdrawn';

export interface Hit {
  documentId: string;
  designation: string | null;
  title: string;
  section: string;
  page: number;
  /** Plain text; a hit sits between U+E000 and U+E001. Never an HTML string. */
  snippet: string;
  validity: Validity;
  replacedBy: string | null;
  /** The validity came from Kodex VITRUVIUS, not from an administrator here. */
  validitySynced: boolean;
  /** The text was recognized from a scan and may have errors. */
  ocr: boolean;
}
export interface Section { section: string; count: number }
/** A row of a section's list. */
export interface ListedDocument { id: string; designation: string | null; title: string; section: string; status: 'indexed' | 'scan' | 'unsupported'; validity: Validity; replacedBy: string | null; validitySynced: boolean; ocr: boolean }

export interface NormDocument {
  id: string;
  designation: string | null;
  title: string;
  section: string;
  sourceUrl: string | null;
  fileName: string;
  entry: string | null;
  format: 'pdf' | 'docx' | 'doc' | 'html' | 'zip' | 'rar' | 'unknown';
  status: 'indexed' | 'scan' | 'unsupported';
  reason: string | null;
  pageCount: number;
  validity: Validity;
  /** The designation an administrator typed; `replacedById` when that document is in the library. */
  replacedBy: string | null;
  replacedById: string | null;
  validityNote: string | null;
  /** With `validitySynced`, when Kodex VITRUVIUS set it. */
  validitySetAt: string | null;
  /** The validity came from Kodex VITRUVIUS; an administrator's own status here replaces it for good. */
  validitySynced: boolean;
  /** The text was recognized from a scan and may have errors. */
  ocr: boolean;
}

export interface Page {
  documentId: string;
  designation: string | null;
  page: number;
  pageCount: number;
  text: string;
  /** Absent for an anonymous reader. */
  marks?: Mark[];
}

export interface Mark {
  id: string;
  documentId: string;
  page: number;
  quote: string;
  note: string | null;
  visibility: Visibility;
  document: { designation: string | null; title: string; status: DocumentStatus };
  /** Person ids; filled for the owner only. */
  sharedWith: string[];
  organizationId?: string | null;
  owner: PersonRef;
  mine: boolean;
  createdAt: string;
}

export interface Favorite { documentId: string; designation: string | null; title: string; status: DocumentStatus; addedAt: string }

export interface PackDocument { id: string; designation: string | null; title: string; section: string; status: DocumentStatus; validity: Validity; replacedBy: string | null; validitySynced: boolean; ocr: boolean }
export interface Pack {
  id: string;
  name: string;
  visibility: Visibility;
  /** Null for a pack «для всех». */
  owner: PersonRef | null;
  mine: boolean;
  /** Filled for the owner only. */
  sharedWith: PersonRef[];
  organizationId?: string | null;
  documents: PackDocument[];
}

export interface AdminPerson {
  id: string;
  name: string;
  note: string;
  admin: boolean;
  admitted: boolean;
  signIn: 'key' | 'vitruvius';
  keyHint: string | null;
  lastSeenAt: string | null;
}

export interface ScanResult { indexed: number; unchanged: number; scans: number; unsupported: number; missing: number; recognized: number; unrecognized: number; embedded: number; error: string | null;
  /** Folders (relative to the library, `.` is the library itself) the scan could not list. */
  unlisted: string[] }
export interface AdminState {
  scan: {
    running: boolean;
    total: number;
    done: number;
    /** The file, or while `recognizing` the scan, or while `embedding` the document, being read now. */
    current: string | null;
    /** Files are read; scans are being recognized, `page` of `pages` of `current`. */
    recognizing: boolean;
    /** Scans are done; documents are embedded for search by meaning, `current` is document `page` of `pages`. */
    embedding: boolean;
    page: number;
    pages: number;
    startedAt: string | null;
    finishedAt: string | null;
    nextAt: string | null;
    last: ScanResult | null;
  };
  counts: { indexed: number; scan: number; unsupported: number; missing: number; replaced: number; withdrawn: number; recognized: number; unrecognized: number;
    /** Indexed documents with passages of the current model, found by meaning too. */
    embedded: number };
  pages: number;
  databaseBytes: number;
  libraryBytes: number;
  scanMinutes: number;
  /** Statuses from Kodex VITRUVIUS; null when the instance has no source. `error` is a code: the last try changed nothing. */
  validitySync: { source: string; checkedAt: string | null; applied: number; error: string | null } | null;
}
export interface Problem { id: string; path: string; entry: string | null; status: 'scan' | 'unsupported'; reason: string | null; indexedAt: string }
export interface Settings { name: string; anonymousRead: boolean; ssoAccess: 'all' | 'list'; scanMinutes: number; cloudFragments: boolean; /** Read only: organizations come from VITRUVIUS. */ organizations?: boolean }

export interface MarkBody { documentId: string; page: number; quote: string; note?: string; visibility?: Visibility; sharedWith?: string[]; organizationId?: string }
export interface MarkChange { note?: string; visibility?: Visibility; sharedWith?: string[]; organizationId?: string }
export interface PackBody { name: string; visibility?: Visibility; sharedWith?: string[] }
export interface PackChange { name?: string; visibility?: Visibility; sharedWith?: string[]; organizationId?: string }
export interface PersonBody { name: string; note?: string }
export interface PersonChange { name?: string; note?: string; admin?: boolean; admitted?: boolean }
export interface SearchOptions { limit?: number; pack?: string; section?: string; document?: string }

/** The name from a `Content-Disposition` header: the UTF-8 form first, then the plain one. */
export function fileNameOf(header: string | null): string | null {
  if (!header) return null;
  const utf8 = /filename\*\s*=\s*UTF-8''([^;]+)/i.exec(header);
  if (utf8) {
    try {
      return decodeURIComponent(utf8[1].trim());
    } catch {
      // fall through to the plain name
    }
  }
  const plain = /filename\s*=\s*(?:"([^"]*)"|([^;]+))/i.exec(header);
  return (plain?.[1] ?? plain?.[2])?.trim() || null;
}

/** Any of the words instead of all of them; null when there is nothing to loosen (one word, or the query has operators of its own). */
export function anyWord(q: string): string | null {
  const words = q.split(/\s+/).filter(Boolean);
  const loose = words.join(' or ');
  return words.length < 2 || loose.length > 200 || /["]|(^|\s)(-|or\s)/i.test(q) ? null : loose;
}

/** Ids go into URL paths encoded. */
const u = encodeURIComponent;

const query = (values: Record<string, string | number | undefined>) => {
  let params = new HttpParams();
  for (const [key, value] of Object.entries(values)) if (value !== undefined && value !== '') params = params.set(key, value);
  return params;
};

@Injectable({ providedIn: 'root' })
export class Api {
  private readonly http = inject(HttpClient);

  // Service and people
  info() { return this.http.get<Info>('/api/info'); }
  /** With `key` the request signs in as that key instead of the stored one (the sign-in page). */
  /** Drops the cookie of the VITRUVIUS sign-in. */
  dropCookie() { return this.http.post('/api/sign-out', null); }
  me(key?: string) {
    return this.http.get<Me>('/api/me', key ? { headers: { Authorization: `Bearer ${key}` } } : {});
  }
  people() { return this.http.get<PersonRef[]>('/api/people'); }

  // Norms
  search(q: string, options: SearchOptions = {}) {
    return this.http.get<Hit[]>('/api/norms/search', { params: query({ q, ...options }) });
  }
  /** All the words; when they are nowhere together, any of them (`loose`). */
  searchAny(q: string, options: SearchOptions = {}) {
    const any = anyWord(q);
    return this.search(q, options).pipe(
      switchMap((hits) => (hits.length || !any ? of({ hits, loose: false }) : this.search(any, options).pipe(map((hits) => ({ hits, loose: true }))))),
    );
  }
  /** With `q`, only the documents the search finds are counted. */
  sections(options: { pack?: string; q?: string } = {}) { return this.http.get<Section[]>('/api/norms/sections', { params: query(options) }); }
  /** As `searchAny`: the filter beside its results counts the same words. */
  sectionsAny(options: { pack?: string; q?: string }) {
    const any = options.q ? anyWord(options.q) : null;
    return this.sections(options).pipe(switchMap((s) => (s.length || !any ? of(s) : this.sections({ ...options, q: any }))));
  }
  documents(section: string) { return this.http.get<ListedDocument[]>('/api/norms/documents', { params: query({ section }) }); }
  document(id: string) { return this.http.get<NormDocument>(`/api/norms/documents/${u(id)}`); }
  /** Administrators only; answers the new card. */
  setValidity(id: string, body: { validity: Validity; replacedBy?: string | null; note?: string | null }) {
    return this.http.put<NormDocument>(`/api/norms/documents/${u(id)}/validity`, body);
  }
  page(id: string, page: number) { return this.http.get<Page>(`/api/norms/documents/${u(id)}/pages/${page}`); }
  /** The file needs the key in a header, so it is fetched and saved, not linked. */
  downloadFile(id: string) { return this.save(`/api/norms/documents/${u(id)}/file`, 'document'); }

  // Marks and favourites
  marks(document?: string) { return this.http.get<Mark[]>('/api/marks', { params: query({ document }) }); }
  addMark(body: MarkBody) { return this.http.post<{ id: string }>('/api/marks', body); }
  changeMark(id: string, body: MarkChange) { return this.http.patch<void>(`/api/marks/${u(id)}`, body); }
  deleteMark(id: string) { return this.http.delete<void>(`/api/marks/${u(id)}`); }
  favorites() { return this.http.get<Favorite[]>('/api/favorites'); }
  addFavorite(id: string) { return this.http.put<void>(`/api/favorites/${u(id)}`, null); }
  removeFavorite(id: string) { return this.http.delete<void>(`/api/favorites/${u(id)}`); }

  // Packs
  packs() { return this.http.get<Pack[]>('/api/packs'); }
  addPack(body: PackBody) { return this.http.post<{ id: string }>('/api/packs', body); }
  changePack(id: string, body: PackChange) { return this.http.patch<void>(`/api/packs/${u(id)}`, body); }
  deletePack(id: string) { return this.http.delete<void>(`/api/packs/${u(id)}`); }
  addToPack(packId: string, docId: string) { return this.http.put<void>(`/api/packs/${u(packId)}/documents/${u(docId)}`, null); }
  removeFromPack(packId: string, docId: string) { return this.http.delete<void>(`/api/packs/${u(packId)}/documents/${u(docId)}`); }

  // Administration
  adminPeople() { return this.http.get<AdminPerson[]>('/api/admin/people'); }
  addPerson(body: PersonBody) { return this.http.post<{ id: string; key: string }>('/api/admin/people', body); }
  changePerson(id: string, body: PersonChange) { return this.http.patch<void>(`/api/admin/people/${u(id)}`, body); }
  removePerson(id: string) { return this.http.delete<void>(`/api/admin/people/${u(id)}`); }
  newKey(id: string) { return this.http.post<{ key: string }>(`/api/admin/people/${u(id)}/key`, null); }
  revokeKey(id: string) { return this.http.delete<void>(`/api/admin/people/${u(id)}/key`); }
  state() { return this.http.get<AdminState>('/api/admin/state'); }
  problems(status?: 'scan' | 'unsupported') { return this.http.get<Problem[]>('/api/admin/problems', { params: query({ status }) }); }
  problemsCsv(status?: 'scan' | 'unsupported') {
    return this.save('/api/admin/problems.csv', 'kodex-problems.csv', query({ status }));
  }
  scan() { return this.http.post<void>('/api/admin/scan', null); }
  settings() { return this.http.get<Settings>('/api/admin/settings'); }
  saveSettings(body: Settings) { return this.http.put<void>('/api/admin/settings', body); }

  private async save(url: string, fallbackName: string, params?: HttpParams): Promise<void> {
    let response;
    try {
      response = await firstValueFrom(this.http.get(url, { params, observe: 'response', responseType: 'blob' }));
    } catch (e) {
      throw await readable(e);
    }
    const link = document.createElement('a');
    link.href = URL.createObjectURL(response.body as Blob);
    link.download = fileNameOf(response.headers.get('Content-Disposition')) ?? fallbackName;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href)); // not in the same tick: some browsers would cancel the download
  }
}

/** A refused download has its problem+json in a blob; open it so `errorText` finds the code. */
async function readable(e: unknown): Promise<unknown> {
  if (!(e instanceof HttpErrorResponse) || !(e.error instanceof Blob)) return e;
  try {
    return new HttpErrorResponse({ error: JSON.parse(await e.error.text()), status: e.status, statusText: e.statusText });
  } catch {
    return e;
  }
}
