import { useState } from "react";
import { useNavigate } from "react-router-dom";
import { Button } from "../components/Button";
import { PasswordLoginForm } from "../components/PasswordLoginForm";
import { PasswordRegisterForm } from "../components/PasswordRegisterForm";
import { useAuth } from "../helpers/useAuth";
import styles from "./login.module.css";

export default function LoginPage() {
  const [mode, setMode] = useState<"login" | "register">("login");
  const { authState, logout } = useAuth();
  const navigate = useNavigate();

  if (authState.type === "authenticated") {
    return <main className={styles.shell} dir="rtl"><section className={styles.card}>
      <div className={styles.mark}>ف</div><h1>شما وارد سامانه شده‌اید</h1>
      <p>برای ادامه کار به محیط حسابداری برگردید.</p>
      <Button onClick={() => navigate("/")}>ورود به داشبورد</Button>
      <Button variant="secondary" onClick={async () => { try { await logout(); } catch (error) { console.error("Logout failed", error); } }}>خروج و ورود با حساب دیگر</Button>
    </section></main>;
  }

  return <main className={styles.shell} dir="rtl">
    <section className={styles.card}>
      <div className={styles.brand}>
        <div className={styles.mark}>س</div>
        <div><strong>سامانه مالی و جامع هوشمند</strong><span>محیط امن مالی و مدیریتی</span></div>
      </div>
      <h1>{mode === "login" ? "ورود به حساب کاربری" : "ساخت حساب کاربری"}</h1>
      <p className={styles.intro}>{mode === "login" ? "برای دسترسی امن به اطلاعات و ابزارهای مالی وارد شوید." : "برای ایجاد فضای کاری خود، اطلاعات زیر را وارد کنید."}</p>
      <div className={styles.switcher}>
        <button type="button" className={mode === "login" ? styles.selected : ""} onClick={() => setMode("login")}>ورود</button>
        <button type="button" className={mode === "register" ? styles.selected : ""} onClick={() => setMode("register")}>ثبت‌نام</button>
      </div>
      {mode === "login" ? <PasswordLoginForm className={styles.form} /> : <PasswordRegisterForm className={styles.form} />}
      <div className={styles.footnote}>اطلاعات حساب شما برای احراز هویت و محافظت از داده‌های مالی استفاده می‌شود.</div>
    </section>
    <button type="button" className={styles.back} onClick={() => navigate("/demo-scenario")}>بازگشت به پروژه نمونه</button>
  </main>;
}