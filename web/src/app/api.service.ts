import { HttpClient, HttpHeaders, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

export type UserRole = 'Admin' | 'Analyst' | 'User';

export interface TokenResponse {
  accessToken: string;
  tokenType: string;
  expiresIn: number;
}

export interface Citation {
  documentId: string;
  chunkId: string;
  title: string;
  score: number;
  excerpt: string;
}

export interface ChatResponse {
  conversationId: string;
  answer: string;
  citations: Citation[];
  usage: {
    provider: string;
    model: string;
    promptTokens: number;
    completionTokens: number;
    estimatedCostUsd: number;
    latencyMs: number;
  };
  findings: string[];
}

export interface Conversation {
  id: string;
  title: string;
  createdAt: string;
}

export interface ConversationMessage {
  id: string;
  role: string;
  content: string;
  createdAt: string;
}

export interface DocumentSummary {
  id: string;
  title: string;
  source: string;
  ownerId: string;
  chunkCount: number;
  createdAt: string;
}

@Injectable({ providedIn: 'root' })
export class ApiService {
  private readonly http = inject(HttpClient);
  private accessToken: string | null = null;

  get isAuthenticated(): boolean {
    return this.accessToken !== null;
  }

  createDevelopmentToken(userId: string, role: UserRole): Observable<TokenResponse> {
    const params = new HttpParams().set('userId', userId).set('role', role);
    return this.http.post<TokenResponse>('/api/dev/token', null, { params });
  }

  setAccessToken(token: string | null): void {
    this.accessToken = token;
  }

  listConversations(): Observable<Conversation[]> {
    return this.http.get<Conversation[]>('/api/chat/conversations', { headers: this.authHeaders() });
  }

  getMessages(conversationId: string): Observable<ConversationMessage[]> {
    return this.http.get<ConversationMessage[]>(
      `/api/chat/conversations/${encodeURIComponent(conversationId)}/messages`,
      { headers: this.authHeaders() },
    );
  }

  ask(message: string, conversationId: string | null): Observable<ChatResponse> {
    return this.http.post<ChatResponse>(
      '/api/chat',
      { message, conversationId },
      { headers: this.authHeaders() },
    );
  }

  listKnowledge(): Observable<DocumentSummary[]> {
    return this.http.get<DocumentSummary[]>('/api/knowledge', { headers: this.authHeaders() });
  }

  ingestDocument(title: string, source: string, content: string): Observable<DocumentSummary> {
    return this.http.post<DocumentSummary>(
      '/api/knowledge',
      { title, source, content },
      { headers: this.authHeaders() },
    );
  }

  deleteDocument(id: string): Observable<void> {
    return this.http.delete<void>(`/api/knowledge/${encodeURIComponent(id)}`, {
      headers: this.authHeaders(),
    });
  }

  private authHeaders(): HttpHeaders {
    if (!this.accessToken) {
      throw new Error('Sign in before making an authenticated API request.');
    }

    return new HttpHeaders({ Authorization: `Bearer ${this.accessToken}` });
  }
}
