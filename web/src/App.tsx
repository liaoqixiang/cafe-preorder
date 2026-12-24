import { useEffect } from 'react';
import { Link, matchRoute, usePathname } from './router.tsx';
import { ShopPage } from './customer/ShopPage.tsx';
import { OrderStatusPage } from './customer/OrderStatusPage.tsx';
import { StaffPage } from './staff/StaffPage.tsx';

export function App() {
  const route = matchRoute(usePathname());

  useEffect(() => {
    if (route.name === 'home') document.title = 'Cafe pre-order';
    if (route.name === 'not-found') document.title = 'Page not found';
  }, [route.name]);

  switch (route.name) {
    case 'home':
      return <Home />;
    case 'shop':
      return <ShopPage key={route.slug} slug={route.slug} />;
    case 'order':
      return <OrderStatusPage key={`${route.slug}/${route.code}`} slug={route.slug} code={route.code} />;
    case 'staff':
      return <StaffPage />;
    case 'not-found':
      return <NotFound />;
  }
}

function Home() {
  return (
    <main className="page" id="main">
      <h1>Order ahead, skip the queue</h1>
      <p>Choose your coffee and food, pick a time, and collect it from the counter.</p>
      <ul className="link-list">
        <li>
          <Link className="button button-primary" href="/s/demo">
            Order from the demo cafe
          </Link>
        </li>
        <li>
          <Link className="button" href="/staff">
            Staff sign-in
          </Link>
        </li>
      </ul>
    </main>
  );
}

function NotFound() {
  return (
    <main className="page" id="main">
      <h1>Page not found</h1>
      <p>
        <Link href="/">Go to the home page</Link>
      </p>
    </main>
  );
}
