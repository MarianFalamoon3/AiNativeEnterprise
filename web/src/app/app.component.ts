import { HttpErrorResponse } from '@angular/common/http';
import { CommonModule } from '@angular/common';
import { Component, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import {
  ApiService,
  ChatResponse,
  Conversation,
  ConversationMessage,
  DocumentSummary,
  UserRole,
} from './api.service';

interface ChatEntry {
  role: 'user' | 'assistant';
  content: string;
  citations?: ChatResponse['citations'];
  usage?: ChatResponse['usage'];
}

@Component({
  selector: 'ane-root',
  standalone: true,
  imports: [CommonModule, FormsModule],
  template: `
    <div class="app-shell">
      <header class="topbar">
        <a class="brand" href="/" aria-label="Northstar home">
          <span class="brand-mark"><span></span><span></span><span></span><span></span></span>
          <span class="brand-name">northstar<span> / enterprise</span></span>
        </a>
        <div class="topbar-right">
          <span class="environment"><i></i> Local environment</span>
          @if (signedIn) {
            <span class="user-chip"><span class="user-avatar">{{ initials }}</span>{{ userId }} <b>{{ role }}</b></span>
            <button class="button button-quiet button-small" (click)="signOut()">Sign out</button>
          }
        </div>
      </header>

      @if (!signedIn) {
        <main class="login-page">
          <div class="login-card">
            <div class="eyebrow"><span class="eyebrow-dot"></span> YOUR PRIVATE AI WORKSPACE</div>
            <h1>Make knowledge<br>work <em>for you.</em></h1>
            <p class="login-copy">Connect to your local enterprise API to chat with your knowledge base and explore conversations.</p>
            <form (ngSubmit)="signIn()" class="login-form">
              <label for="userId">User ID</label>
              <input id="userId" name="userId" [(ngModel)]="userIdInput" maxlength="200" required autocomplete="username">
              <label for="role">Workspace role</label>
              <select id="role" name="role" [(ngModel)]="roleInput">
                <option value="Admin">Administrator</option>
                <option value="Analyst">Analyst</option>
                <option value="User">User</option>
              </select>
              <button class="button button-primary sign-in-button" type="submit" [disabled]="busy || !userIdInput.trim()">
                {{ busy ? 'Connecting…' : 'Continue to workspace' }} <span aria-hidden="true">↗</span>
              </button>
            </form>
            <div class="login-note"><span class="shield">⌑</span><span><strong>Development sign-in</strong><br>Uses the API’s local token endpoint. Never use this flow in production.</span></div>
            @if (error) { <div class="error-banner" role="alert">{{ error }}</div> }
          </div>
          <div class="login-art" aria-hidden="true">
            <div class="art-orbit orbit-one"></div><div class="art-orbit orbit-two"></div>
            <div class="art-core"><span>✳</span></div>
            <div class="art-caption"><span>01</span> Grounded in your knowledge</div>
          </div>
        </main>
      } @else {
        <div class="workspace">
          <aside class="sidebar">
            <button class="button button-primary new-chat" (click)="newChat()"><span>＋</span> New conversation</button>
            <div class="sidebar-label">WORKSPACE</div>
            <button class="nav-item" [class.nav-active]="activeView === 'chat'" (click)="showChat()"><span class="nav-icon">◌</span> Conversations <span class="nav-count">{{ conversations.length }}</span></button>
            @if (canManageKnowledge) {
              <button class="nav-item" [class.nav-active]="activeView === 'knowledge'" (click)="showKnowledge()"><span class="nav-icon">▤</span> Knowledge base <span class="nav-count">{{ documents.length }}</span></button>
            }
            <div class="sidebar-label history-label">RECENT</div>
            <div class="conversation-list">
              @for (conversation of conversations; track conversation.id) {
                <button class="conversation-item" [class.conversation-active]="conversation.id === conversationId" (click)="openConversation(conversation)">
                  <span class="conversation-icon">↳</span><span>{{ conversation.title || 'New conversation' }}</span>
                </button>
              } @empty {
                <p class="empty-sidebar">Your conversations will appear here.</p>
              }
            </div>
            <div class="sidebar-footer">
              <div class="connection-status"><i></i><span>API connected<br><small>localhost:5118</small></span></div>
              <span class="footer-version">NORTHSTAR · LOCAL</span>
            </div>
          </aside>

          <main class="main-content">
            @if (activeView === 'chat') {
              <section class="chat-view">
                @if (messages.length === 0) {
                  <div class="welcome">
                    <div class="welcome-kicker"><span class="sparkle">✳</span> A little more clarity, every day</div>
                    <h1>Good to have you<br>here, <em>{{ firstName }}.</em></h1>
                    <p>Ask a question. I’ll find the signal in your enterprise knowledge.</p>
                    <div class="suggestions">
                      <button (click)="useSuggestion('What knowledge is available to me?')"><span>⌕</span><span><strong>Explore your knowledge</strong><small>What information is available?</small></span><b>↗</b></button>
                      <button (click)="useSuggestion('Summarize the key information in the knowledge base.')"><span>✳</span><span><strong>Get a quick summary</strong><small>Surface key ideas and details</small></span><b>↗</b></button>
                      <button (click)="useSuggestion('What are the main themes in our documents?')"><span>⌁</span><span><strong>Find the bigger picture</strong><small>Connect ideas across documents</small></span><b>↗</b></button>
                    </div>
                  </div>
                } @else {
                  <div class="message-list">
                    @for (message of messages; track $index) {
                      <article class="message" [class.user-message]="message.role === 'user'">
                        @if (message.role === 'assistant') { <span class="assistant-mark">✳</span> }
                        <div class="message-body">
                          <div class="message-author">{{ message.role === 'user' ? 'You' : 'Northstar' }}</div>
                          <div class="message-content">{{ message.content }}</div>
                          @if (message.citations?.length) {
                            <div class="citations">
                              <div class="citation-heading">SOURCES <span>{{ message.citations!.length }}</span></div>
                              @for (citation of message.citations; track citation.chunkId) {
                                <div class="citation-card"><span class="citation-icon">▤</span><div><strong>{{ citation.title }}</strong><p>{{ citation.excerpt }}</p></div><span class="citation-score">{{ citation.score | number:'1.0-2' }}</span></div>
                              }
                            </div>
                          }
                          @if (message.usage) {
                            <div class="response-meta">{{ message.usage.model }} <span>·</span> {{ message.usage.latencyMs }} ms <span>·</span> {{ message.usage.promptTokens + message.usage.completionTokens }} tokens</div>
                          }
                        </div>
                      </article>
                    }
                    @if (busy) { <div class="thinking"><span class="assistant-mark">✳</span><div><span></span><span></span><span></span> Thinking through your knowledge…</div></div> }
                  </div>
                }
                <div class="composer-wrap">
                  @if (error) { <div class="inline-error" role="alert">{{ error }}</div> }
                  <form class="composer" (ngSubmit)="sendMessage()">
                    <textarea name="message" [(ngModel)]="draft" (keydown)="onComposerKeydown($event)" placeholder="Ask anything about your knowledge…" rows="1" maxlength="8000" [disabled]="busy"></textarea>
                    <div class="composer-bottom"><span>AI can make mistakes. Verify important information.</span><button class="send-button" type="submit" [disabled]="busy || !draft.trim()" aria-label="Send message">↑</button></div>
                  </form>
                </div>
              </section>
            } @else {
              <section class="knowledge-view">
                <div class="page-heading"><div><div class="eyebrow">YOUR ORGANIZATION’S KNOWLEDGE</div><h1>Knowledge <em>base</em></h1><p>Manage the documents grounding your AI conversations.</p></div><button class="button button-primary" (click)="showUpload = !showUpload">{{ showUpload ? 'Close' : '＋ Add document' }}</button></div>
                @if (showUpload) {
                  <form class="upload-card" (ngSubmit)="addDocument()">
                    <div class="upload-title"><span class="upload-icon">＋</span><div><strong>Add a knowledge document</strong><p>Paste text content to make it searchable in chat.</p></div></div>
                    <label for="docTitle">Document title</label><input id="docTitle" name="docTitle" [(ngModel)]="documentTitle" maxlength="300" required placeholder="e.g. Employee handbook">
                    <label for="docSource">Source <small>optional</small></label><input id="docSource" name="docSource" [(ngModel)]="documentSource" maxlength="1000" placeholder="e.g. HR / Policies">
                    <label for="docContent">Content</label><textarea id="docContent" name="docContent" [(ngModel)]="documentContent" maxlength="1000000" required rows="7" placeholder="Paste document text here…"></textarea>
                    <div class="upload-actions"><span>Up to 1 MB of text</span><button class="button button-primary" type="submit" [disabled]="busy || !documentTitle.trim() || !documentContent.trim()">{{ busy ? 'Adding…' : 'Add to knowledge base' }}</button></div>
                  </form>
                }
                @if (error) { <div class="error-banner" role="alert">{{ error }}</div> }
                <div class="document-toolbar"><span>{{ documents.length }} DOCUMENT{{ documents.length === 1 ? '' : 'S' }}</span><button class="button button-quiet button-small" (click)="loadDocuments()">↻ Refresh</button></div>
                <div class="document-list">
                  @for (document of documents; track document.id) {
                    <article class="document-card"><div class="document-icon">▤</div><div class="document-info"><h2>{{ document.title }}</h2><p>{{ document.source || 'No source' }} <span>·</span> {{ document.chunkCount }} chunks <span>·</span> Added {{ document.createdAt | date:'mediumDate' }}</p></div>@if (role === 'Admin') { <button class="delete-button" (click)="deleteDocument(document)" [disabled]="busy" [attr.aria-label]="'Delete ' + document.title">⌫</button> }</article>
                  } @empty {
                    <div class="empty-documents"><span>▤</span><strong>No documents yet</strong><p>Add a document to give your AI conversations useful context.</p></div>
                  }
                </div>
              </section>
            }
          </main>
        </div>
      }
    </div>
  `,
  styleUrl: './app.component.css',
})
export class AppComponent {
  private readonly api = inject(ApiService);

  userIdInput = 'local-user';
  roleInput: UserRole = 'Admin';
  userId = '';
  role: UserRole = 'User';
  activeView: 'chat' | 'knowledge' = 'chat';
  conversations: Conversation[] = [];
  documents: DocumentSummary[] = [];
  messages: ChatEntry[] = [];
  conversationId: string | null = null;
  draft = '';
  error = '';
  busy = false;
  showUpload = false;
  documentTitle = '';
  documentSource = '';
  documentContent = '';

  get signedIn(): boolean {
    return this.api.isAuthenticated;
  }

  get canManageKnowledge(): boolean {
    return this.role === 'Admin' || this.role === 'Analyst';
  }

  get firstName(): string {
    return this.userId.split(/[-_.\s]/, 2)[0] || 'there';
  }

  get initials(): string {
    return this.firstName.slice(0, 2).toUpperCase();
  }

  async signIn(): Promise<void> {
    this.busy = true;
    this.error = '';
    try {
      const response = await firstValueFrom(this.api.createDevelopmentToken(this.userIdInput.trim(), this.roleInput));
      this.api.setAccessToken(response.accessToken);
      this.userId = this.userIdInput.trim();
      this.role = this.roleInput;
      await this.loadWorkspace();
    } catch (error: unknown) {
      this.error = this.errorMessage(error);
    } finally {
      this.busy = false;
    }
  }

  signOut(): void {
    this.api.setAccessToken(null);
    this.userId = '';
    this.role = 'User';
    this.conversations = [];
    this.documents = [];
    this.messages = [];
    this.conversationId = null;
    this.error = '';
    this.activeView = 'chat';
  }

  async loadWorkspace(): Promise<void> {
    const conversations = firstValueFrom(this.api.listConversations());
    const documents = this.canManageKnowledge ? firstValueFrom(this.api.listKnowledge()) : Promise.resolve([]);
    [this.conversations, this.documents] = await Promise.all([conversations, documents]);
  }

  newChat(): void {
    this.conversationId = null;
    this.messages = [];
    this.draft = '';
    this.error = '';
    this.activeView = 'chat';
  }

  showChat(): void {
    this.activeView = 'chat';
    this.error = '';
  }

  async showKnowledge(): Promise<void> {
    if (!this.canManageKnowledge) return;
    this.activeView = 'knowledge';
    this.error = '';
    await this.loadDocuments();
  }

  async loadDocuments(): Promise<void> {
    if (!this.canManageKnowledge) return;
    try {
      this.documents = await firstValueFrom(this.api.listKnowledge());
    } catch (error: unknown) {
      this.error = this.errorMessage(error);
    }
  }

  async openConversation(conversation: Conversation): Promise<void> {
    this.activeView = 'chat';
    this.busy = true;
    this.error = '';
    try {
      const history = await firstValueFrom(this.api.getMessages(conversation.id));
      this.conversationId = conversation.id;
      this.messages = this.toChatEntries(history);
    } catch (error: unknown) {
      this.error = this.errorMessage(error);
    } finally {
      this.busy = false;
    }
  }

  useSuggestion(value: string): void {
    this.draft = value;
    void this.sendMessage();
  }

  onComposerKeydown(event: KeyboardEvent): void {
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      void this.sendMessage();
    }
  }

  async sendMessage(): Promise<void> {
    const message = this.draft.trim();
    if (!message || this.busy) return;
    this.busy = true;
    this.error = '';
    this.messages = [...this.messages, { role: 'user', content: message }];
    this.draft = '';
    try {
      const response = await firstValueFrom(this.api.ask(message, this.conversationId));
      this.conversationId = response.conversationId;
      this.messages = [...this.messages, {
        role: 'assistant',
        content: response.answer,
        citations: response.citations,
        usage: response.usage,
      }];
      this.conversations = await firstValueFrom(this.api.listConversations());
    } catch (error: unknown) {
      this.error = this.errorMessage(error);
    } finally {
      this.busy = false;
    }
  }

  async addDocument(): Promise<void> {
    this.busy = true;
    this.error = '';
    try {
      await firstValueFrom(this.api.ingestDocument(
        this.documentTitle.trim(),
        this.documentSource.trim() || 'upload',
        this.documentContent.trim(),
      ));
      this.documentTitle = '';
      this.documentSource = '';
      this.documentContent = '';
      this.showUpload = false;
      await this.loadDocuments();
    } catch (error: unknown) {
      this.error = this.errorMessage(error);
    } finally {
      this.busy = false;
    }
  }

  async deleteDocument(document: DocumentSummary): Promise<void> {
    if (this.role !== 'Admin' || !window.confirm(`Delete “${document.title}” from the knowledge base?`)) return;
    this.busy = true;
    this.error = '';
    try {
      await firstValueFrom(this.api.deleteDocument(document.id));
      this.documents = this.documents.filter((item) => item.id !== document.id);
    } catch (error: unknown) {
      this.error = this.errorMessage(error);
    } finally {
      this.busy = false;
    }
  }

  private toChatEntries(history: ConversationMessage[]): ChatEntry[] {
    return history
      .filter((message) => message.role === 'user' || message.role === 'assistant')
      .map((message) => ({ role: message.role as ChatEntry['role'], content: message.content }));
  }

  private errorMessage(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      if (error.status === 0) return 'Could not reach the API. Start the .NET service at http://localhost:5118 and try again.';
      if (error.status === 401) return 'Your development token may have expired. Sign out and sign in again.';
      if (error.status === 403) return 'Your current role is not permitted to perform that action.';
      if (typeof error.error === 'string' && error.error.trim()) return error.error;
      return `The API returned an error (${error.status}). Please try again.`;
    }
    return error instanceof Error ? error.message : 'Something went wrong. Please try again.';
  }
}
