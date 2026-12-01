import {MAX_ACCOUNT_LEVEL,accountLevelFromCode,expectedCodeLength,nextChildCode,validateAccountCode} from "./accountCoding";

describe("account coding engine",()=>{
 it("supports کل + معین + 10 detail layers",()=>{
  expect(MAX_ACCOUNT_LEVEL).toBe(11);
  expect(accountLevelFromCode("1")).toBe(0);
  expect(accountLevelFromCode("11")).toBe(1);
  expect(accountLevelFromCode("110101")).toBe(3);
  expect(expectedCodeLength(11)).toBe(22);
 });
 it("generates the next two-digit child segment safely",()=>{
  expect(nextChildCode("1102",["110201","110202","110205"])).toBe("110206");
 });
 it("rejects invalid parent/length combinations",()=>{
  expect(validateAccountCode("110299",3,"1102")).toBeNull();
  expect(validateAccountCode("120299",3,"1102")).toContain("زیرمجموعه");
  expect(validateAccountCode("1102",3,"11")).toContain("6 رقم");
 });
});