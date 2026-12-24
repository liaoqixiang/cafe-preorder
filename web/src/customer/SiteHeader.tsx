import type { ReactNode } from 'react';
import { Link } from '../router.tsx';

export function SiteHeader({ children }: { children?: ReactNode }) {
  return (
    <header className="site-header">
      <a className="visually-hidden" href="#main">
        Skip to content
      </a>
      <p>
        <Link href="/">Cafe pre-order</Link>
      </p>
      {children}
    </header>
  );
}
